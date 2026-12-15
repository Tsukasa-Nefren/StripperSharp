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

using System.Collections.Generic;

namespace Kxnrl.StripperSharp.Models;

/// <summary>A stripper file, fully parsed and validated at load time.</summary>
internal sealed class StripperFile
{
    public required string             Path    { get; init; }
    public          List<EntityPattern> Remove { get; } = [];
    public          List<EntityValues>  Add    { get; } = [];
    public          List<ModifyRule>    Modify { get; } = [];

    public bool IsEmpty => Remove.Count == 0 && Add.Count == 0 && Modify.Count == 0;
}

/// <summary>Conditions on an entity (filter/remove, match) or the things to strip from it (delete).</summary>
internal sealed class EntityPattern
{
    public required string                          RawText     { get; init; }
    public          List<(string, ValuePattern)>    Fields      { get; } = [];
    public          List<List<ConnectionPattern>>   Connections { get; } = [];
}

/// <summary>Values to write to an entity (add, insert, replace).</summary>
internal sealed class EntityValues
{
    public required string                         RawText     { get; init; }
    public          List<(string, string)>         Fields      { get; } = [];
    public          List<List<StripperConnection>> Connections { get; } = [];
}

internal sealed class ModifyRule
{
    public required EntityPattern  Match   { get; init; }
    public          EntityPattern? Delete  { get; init; }
    public          EntityValues?  Replace { get; init; }
    public          EntityValues?  Insert  { get; init; }
}
