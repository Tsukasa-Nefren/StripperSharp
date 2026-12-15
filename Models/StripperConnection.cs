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
using System.Text.RegularExpressions;

namespace Kxnrl.StripperSharp.Models;

/// <summary>One io/connections entry as written in the file. A null field was not specified.</summary>
internal sealed class StripperConnection
{
    public string? Output { get; set; }
    public string? Target { get; set; }
    public string? Input  { get; set; }
    public string? Param  { get; set; }
    public float?  Delay  { get; set; }
    public int?    Limit  { get; set; }

    public bool IsInsertable
        => !string.IsNullOrWhiteSpace(Output) && !string.IsNullOrWhiteSpace(Input) && !string.IsNullOrWhiteSpace(Target);
}

/// <summary>The same entry used as a condition. Unspecified fields match anything.</summary>
internal sealed class ConnectionPattern
{
    private const float DelayEpsilon = 0.001f;

    private readonly ValuePattern? _output;
    private readonly ValuePattern? _target;
    private readonly ValuePattern? _input;
    private readonly ValuePattern? _param;
    private readonly float?        _delay;
    private readonly int?          _limit;

    /// <exception cref="ArgumentException">A field holds an invalid regular expression</exception>
    public ConnectionPattern(StripperConnection connection)
    {
        _output = ValuePattern.Create(connection.Output, true);
        _target = ValuePattern.Create(connection.Target, false);
        _input  = ValuePattern.Create(connection.Input,  false);
        _param  = ValuePattern.Create(connection.Param,  true);
        _delay  = connection.Delay;
        _limit  = connection.Limit;
    }

    public bool IsMatch(string output, string target, string input, string param, float delay, int limit)
        => (_input is null || _input.IsMatch(input))
           && (_output is null || _output.IsMatch(output))
           && (_target is null || _target.IsMatch(target))
           && (_param is null || _param.IsMatch(param))
           && (_delay is not { } d || MathF.Abs(delay - d) <= DelayEpsilon)
           && (_limit is not { } l || limit == l);
}

internal sealed class ValuePattern
{
    private readonly string _text;
    private readonly bool   _isPrefix;
    private readonly Regex? _regex;

    private ValuePattern(string text, bool allowWildcard)
    {
        // StripperCS2 파리티(actions.cpp DoesValueMatch): "/.../" 로 감싼 값은 정규식.
        // 원본은 PCRE2_CASELESS + 비앵커 검색(pcre2_match = 부분일치)이므로 동일하게 맞춘다.
        // 이 경로는 모든 매치 키와 io 필드에 적용된다(targetname/classname 한정 아님).
        if (text.Length >= 3 && text[0] == '/' && text[^1] == '/')
        {
            _text  = text;
            _regex = new Regex(text[1..^1], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

            return;
        }

        // 접미 '*' 와일드카드는 StripperSharp 확장(원본엔 없음 — 기존 배포 설정 호환용 유지).
        _isPrefix = allowWildcard && text.EndsWith('*');
        _text     = _isPrefix ? text[..^1] : text;
    }

    /// <exception cref="ArgumentException">The value is an invalid regular expression</exception>
    public static ValuePattern? Create(string? text, bool allowWildcard)
        => text is null ? null : new ValuePattern(text, allowWildcard);

    public bool IsMatch(string value)
    {
        if (_regex is not null)
        {
            return _regex.IsMatch(value);
        }

        return _isPrefix
            ? value.StartsWith(_text, StringComparison.OrdinalIgnoreCase)
            : value.Equals(_text, StringComparison.OrdinalIgnoreCase);
    }
}
