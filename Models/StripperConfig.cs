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
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Kxnrl.StripperSharp.Models;

internal sealed class StripperConfig
{
    private static readonly EnumerationOptions AnyCase = new ()
    {
        MatchCasing      = MatchCasing.CaseInsensitive,
        MatchType        = MatchType.Simple,
        AttributesToSkip = 0,
    };

    private static readonly EnumerationOptions AnyCaseRecursive = new ()
    {
        MatchCasing           = MatchCasing.CaseInsensitive,
        MatchType             = MatchType.Simple,
        AttributesToSkip      = 0,
        RecurseSubdirectories = true,
    };

    public StripperFile?                    Global        { get; private set; }
    public StripperFile?                    GlobalDefault { get; private set; }
    public Dictionary<string, StripperFile> Lumps         { get; } = new (StringComparer.OrdinalIgnoreCase);

    public bool HasData => Global is not null || GlobalDefault is not null || Lumps.Count > 0;

    private readonly string   _sharpPath;
    private readonly ILogger? _logger;

    private int _files;
    private int _problems;

    public StripperConfig(string sharpPath, ILogger? logger = null)
    {
        _sharpPath = sharpPath;
        _logger    = logger;
    }

    public static string GetLumpKey(string worldName, string lumpName)
        => $"{worldName}::{lumpName}";

    public void Purge()
    {
        Global        = null;
        GlobalDefault = null;
        Lumps.Clear();

        _files    = 0;
        _problems = 0;
    }

    public void Load(string mapName)
    {
        Purge();

        if (FindDirectory(_sharpPath, "stripper") is not { } root)
        {
            _logger?.LogWarning("No stripper directory in {Path}, nothing will be changed", _sharpPath);

            return;
        }

        Global        = LoadFile(FindFile(root, "global.jsonc"));
        GlobalDefault = LoadFile(FindFile(root, "global_default.jsonc"));

        if (FindDirectory(root, "maps") is { } maps && FindDirectory(maps, mapName) is { } mapPath)
        {
            LoadMap(mapName, mapPath);
        }

        _logger?.LogInformation("Loaded {Files} stripper file(s) for {Map} from {Path}, {Problems} problem(s)",
                                _files,
                                mapName,
                                root,
                                _problems);
    }

    private void LoadMap(string mapName, string mapPath)
    {
        var files = Directory.GetFiles(mapPath, "*.jsonc", AnyCaseRecursive);
        Array.Sort(files, StringComparer.Ordinal);

        foreach (var path in files)
        {
            var relative  = Path.GetRelativePath(mapPath, path);
            var directory = Path.GetDirectoryName(relative);

            // Prefab worlds are named with forward slashes by the engine (e.g. "perfab/mako_skybox"),
            // but Path.GetDirectoryName yields backslashes on Windows — normalize so the
            // runtime lookup can ever match for prefab lumps.
            var worldName = string.IsNullOrWhiteSpace(directory) ? mapName : directory.Replace('\\', '/');

            if (LoadFile(path) is { } file
                && !Lumps.TryAdd(GetLumpKey(worldName, Path.GetFileNameWithoutExtension(relative)), file))
            {
                _problems++;
                _logger?.LogWarning("{File} ignored: another file differs only in letter case", path);
            }
        }
    }

    // A broken file is skipped on its own, the others still apply.
    private StripperFile? LoadFile(string? path)
    {
        if (path is null)
        {
            return null;
        }

        try
        {
            var parser = new StripperFileParser(path, _logger);
            var file   = parser.Parse(File.ReadAllText(path, Encoding.UTF8));

            _files++;
            _problems += parser.Problems;

            return file.IsEmpty ? null : file;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            _problems++;
            _logger?.LogError(e, "Failed to load stripper file {File}, skipped", path);

            return null;
        }
    }

    // Linux file names are case-sensitive, and the engine lowercases map names. Packs made on Windows often are not
    // ("Stripper", "ze_Minimal"). The exact name wins, so exactly one directory is ever used.
    private string? FindDirectory(string parent, string name)
        => Find(parent, name, Directory.Exists, Directory.GetDirectories);

    private string? FindFile(string parent, string name)
        => Find(parent, name, File.Exists, Directory.GetFiles);

    private string? Find(string                             parent,
        string                                              name,
        Func<string, bool>                                  exists,
        Func<string, string, EnumerationOptions, string[]>  list)
    {
        var exact = Path.Combine(parent, name);

        if (exists(exact))
        {
            return exact;
        }

        if (!Directory.Exists(parent))
        {
            return null;
        }

        var found = list(parent, name, AnyCase);

        if (found.Length == 0)
        {
            return null;
        }

        Array.Sort(found, StringComparer.Ordinal);

        if (found.Length > 1)
        {
            _problems++;
            _logger?.LogWarning("Several names match '{Name}' ignoring case, using {Path}", name, found[0]);
        }

        return found[0];
    }
}
