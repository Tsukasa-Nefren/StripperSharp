/*
 * StripperSharp
 * Copyright (C) 2023-2025 Kxnrl. All Rights Reserved.
 *
 * This file is part of StripperSharp.
 * ModSharp is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as
 * published by the Free Software Foundation, either version 3 of the
 * License, or (at your option) any later version.
 *
 * ModSharp is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU Affero General Public License for more details.
 *
 * You should have received a copy of the GNU Affero General Public License
 * along with ModSharp. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Kxnrl.StripperSharp.Models;

/// <summary>
///     Turns a jsonc file into rules once, at load time. <br />
///     A mistake only costs the smallest part that is safe to drop: a bad <b>condition</b> drops its whole rule
///     (a missing condition would match too much), a bad <b>value</b> drops just that value.
/// </summary>
internal sealed class StripperFileParser
{
    private static readonly JsonDocumentOptions DocumentOptions = new ()
    {
        CommentHandling     = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string   _path;
    private readonly ILogger? _logger;

    public int Problems { get; private set; }

    public StripperFileParser(string path, ILogger? logger)
    {
        _path   = path;
        _logger = logger;
    }

    /// <exception cref="JsonException">The file is not valid jsonc</exception>
    public StripperFile Parse(string content)
    {
        using var document = JsonDocument.Parse(content, DocumentOptions);

        var file = new StripperFile { Path = _path };

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("The top level must be an object");
        }

        // Community packs repeat top-level keys ("modify", "add", "modify", ...); EnumerateObject returns all of them.
        foreach (var section in document.RootElement.EnumerateObject())
        {
            switch (section.Name.ToLowerInvariant())
            {
                case "remove":
                case "filter":
                    foreach (var entry in Entries(section))
                    {
                        if (ParsePattern(entry, section.Name, true) is { } remove)
                        {
                            file.Remove.Add(remove);
                        }
                    }

                    break;

                case "add":
                    foreach (var entry in Entries(section))
                    {
                        file.Add.Add(ParseValues(entry, section.Name, true));
                    }

                    break;

                case "modify":
                    foreach (var entry in Entries(section))
                    {
                        if (ParseModify(entry) is { } modify)
                        {
                            file.Modify.Add(modify);
                        }
                    }

                    break;

                case "$schema":
                    break;

                default:
                    Report($"unknown section '{section.Name}' ignored", section.Value);

                    break;
            }
        }

        return file;
    }

    // A section is an array of objects, or one object.
    private IEnumerable<JsonElement> Entries(JsonProperty section)
    {
        if (section.Value.ValueKind == JsonValueKind.Object)
        {
            if (HasMembers(section.Value))
            {
                yield return section.Value;
            }

            yield break;
        }

        if (section.Value.ValueKind != JsonValueKind.Array)
        {
            Report($"'{section.Name}' must be an array or an object, ignored", section.Value);

            yield break;
        }

        foreach (var entry in section.Value.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                Report($"'{section.Name}' entry is not an object, ignored", entry);
            }
            else if (HasMembers(entry))
            {
                yield return entry;
            }
        }
    }

    private ModifyRule? ParseModify(JsonElement entry)
    {
        EntityPattern? match   = null;
        EntityPattern? delete  = null;
        EntityValues?  replace = null;
        EntityValues?  insert  = null;

        foreach (var block in entry.EnumerateObject())
        {
            var name = block.Name.ToLowerInvariant();

            if (name is not ("match" or "delete" or "replace" or "insert"))
            {
                Report($"unknown block '{block.Name}' in 'modify' ignored", entry);

                continue;
            }

            if (block.Value.ValueKind != JsonValueKind.Object)
            {
                Report($"'{block.Name}' in 'modify' must be an object", entry);

                if (name == "match")
                {
                    return null;
                }

                continue;
            }

            switch (name)
            {
                case "match":
                    match = ParsePattern(block.Value, "match", true);

                    if (match is null)
                    {
                        return null;
                    }

                    break;
                case "delete":
                    delete = ParsePattern(block.Value, "delete", false);

                    break;
                case "replace":
                    replace = ParseValues(block.Value, "replace", false);

                    break;
                case "insert":
                    insert = ParseValues(block.Value, "insert", true);

                    break;
            }
        }

        if (match is null)
        {
            Report("'modify' without 'match', rule skipped", entry);

            return null;
        }

        return new ModifyRule { Match = match, Delete = delete, Replace = replace, Insert = insert };
    }

    /// <param name="isCondition">
    ///     true: every member is a condition, so an invalid one rejects the block (returns null).<br />
    ///     false ("delete"): members are independent, so only the invalid one is dropped.
    /// </param>
    private EntityPattern? ParsePattern(JsonElement block, string where, bool isCondition)
    {
        var pattern = new EntityPattern { RawText = block.GetRawText() };

        foreach (var (key, element) in Members(block))
        {
            if (IsConnectionKey(key))
            {
                var connections = new List<ConnectionPattern>();

                foreach (var (raw, connection) in ParseConnections(element, where))
                {
                    if (connection is not null && TryPattern(() => new ConnectionPattern(connection), raw, where) is { } parsed)
                    {
                        connections.Add(parsed);
                    }
                    else if (isCondition)
                    {
                        Report($"invalid condition in '{where}', rule skipped", block);

                        return null;
                    }
                }

                pattern.Connections.Add(connections);

                continue;
            }

            var allowWildcard = !isCondition
                                || key.Equals("targetname", StringComparison.OrdinalIgnoreCase)
                                || key.Equals("classname",  StringComparison.OrdinalIgnoreCase);

            if (Text(element) is { } text
                && TryPattern(() => ValuePattern.Create(text, allowWildcard), element, where) is { } value)
            {
                pattern.Fields.Add((key, value));
            }
            else if (isCondition)
            {
                Report($"invalid value of '{key}' in '{where}', rule skipped", block);

                return null;
            }
            else
            {
                Report($"invalid value of '{key}' in '{where}' ignored", element);
            }
        }

        return pattern;
    }

    private EntityValues ParseValues(JsonElement block, string where, bool requireComplete)
    {
        var values = new EntityValues { RawText = block.GetRawText() };

        foreach (var (key, element) in Members(block))
        {
            if (IsConnectionKey(key))
            {
                var connections = new List<StripperConnection>();

                foreach (var (raw, connection) in ParseConnections(element, where))
                {
                    if (connection is null)
                    {
                        continue;
                    }

                    if (requireComplete && !connection.IsInsertable)
                    {
                        Report($"connection in '{where}' has no output, input or target, skipped", raw);

                        continue;
                    }

                    connections.Add(connection);
                }

                values.Connections.Add(connections);
            }
            else if (Text(element) is { } text)
            {
                values.Fields.Add((key, text));
            }
            else
            {
                Report($"invalid value of '{key}' in '{where}' ignored", element);
            }
        }

        return values;
    }

    // StripperCS2 파리티: io 는 배열·단일 객체 양쪽 허용(커뮤니티 팩이 객체형 실사용).
    private IEnumerable<(JsonElement Raw, StripperConnection? Connection)> ParseConnections(JsonElement element, string where)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in element.EnumerateArray())
            {
                yield return (entry, ParseConnection(entry, where));
            }
        }
        else
        {
            yield return (element, ParseConnection(element, where));
        }
    }

    private StripperConnection? ParseConnection(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            Report($"connection in '{where}' is not an object", element);

            return null;
        }

        var connection = new StripperConnection();
        var valid      = true;

        foreach (var field in element.EnumerateObject())
        {
            if (field.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            switch (field.Name.ToLowerInvariant())
            {
                case "output" or "outputname":
                    valid &= (connection.Output = Text(field.Value)) is not null;

                    break;
                case "target" or "targetname":
                    valid &= (connection.Target = Text(field.Value)) is not null;

                    break;
                case "input" or "inputname":
                    valid &= (connection.Input = Text(field.Value)) is not null;

                    break;
                case "param" or "overrideparam":
                    valid &= (connection.Param = Text(field.Value)) is not null;

                    break;
                case "delay":
                    valid &= (connection.Delay = Number(field.Value)) is not null;

                    break;
                case "limit" or "timestofire":
                    valid &= (connection.Limit = Integer(field.Value)) is not null;

                    break;
                case "targettype":
                    break; // always EntityNameOrClassName
                default:
                    Report($"unknown connection field '{field.Name}' in '{where}'", element);

                    // A misspelled condition must not silently widen a match.
                    if (where is not ("add" or "insert" or "replace"))
                    {
                        return null;
                    }

                    break;
            }
        }

        if (!valid)
        {
            Report($"connection in '{where}' has an invalid value, skipped", element);

            return null;
        }

        return connection;
    }

    // Last one wins when a key is repeated inside one block.
    private static Dictionary<string, JsonElement> Members(JsonElement block)
    {
        var members = new Dictionary<string, JsonElement>();

        foreach (var member in block.EnumerateObject())
        {
            members[member.Name] = member.Value;
        }

        return members;
    }

    private static bool HasMembers(JsonElement element)
    {
        using var members = element.EnumerateObject();

        return members.MoveNext();
    }

    private static bool IsConnectionKey(string key)
        => key.Equals("io", StringComparison.OrdinalIgnoreCase) || key.Equals("connections", StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonElement element)
        => element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _                    => null,
        };

    // Numbers are often quoted in community packs ("timestofire": "1").
    private static float? Number(JsonElement element)
        => float.TryParse(Text(element), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)
            ? value
            : null;

    private static int? Integer(JsonElement element)
        => decimal.TryParse(Text(element), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
           && value == decimal.Truncate(value)
           && value is >= int.MinValue and <= int.MaxValue
            ? (int) value
            : null;

    private T? TryPattern<T>(Func<T?> create, JsonElement element, string where) where T : class
    {
        try
        {
            return create();
        }
        catch (ArgumentException e)
        {
            Report($"invalid regular expression in '{where}' ({e.Message})", element);

            return null;
        }
    }

    private void Report(string problem, JsonElement element)
    {
        Problems++;

        var text = element.GetRawText();

        _logger?.LogWarning("{File}: {Problem}\n{Text}", _path, problem, text.Length > 300 ? text[..300] + "..." : text);
    }
}
