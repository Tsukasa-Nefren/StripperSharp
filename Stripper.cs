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
using System.Runtime.InteropServices;
using Kxnrl.StripperSharp.Models;
using Kxnrl.StripperSharp.Natives;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Sharp.Shared;
using Sharp.Shared.Enums;
using Sharp.Shared.Hooks;
using Sharp.Shared.Listeners;
using Sharp.Shared.Objects;

namespace Kxnrl.StripperSharp;

internal sealed unsafe class Stripper : IModSharpModule, IGameListener
{
    // Far above any real map; a larger count means the struct layout is wrong.
    private const int MaxSaneLumpCount = 65536;

    public string DisplayName   => "StripperSharp";
    public string DisplayAuthor => "Kxnrl";

    private static Stripper?                                         _sInstance;
    private static delegate* unmanaged<nint, CSingleWorldRep*, nint> _sTrampoline;

    private readonly ILogger<Stripper> _logger;
    private readonly IModSharp         _modSharp;
    private readonly IDetourHook       _detour;
    private readonly StripperConfig    _config;

    private readonly IConVar _cvarEnableVerbose;

    private int _removed;
    private int _added;
    private int _modified;

    public Stripper(ISharedSystem sharedSystem,
        string                    dllPath,
        string                    sharpPath,
        Version                   version,
        IConfiguration            coreConfiguration,
        bool                      hotReload)
    {
        _logger = sharedSystem.GetLoggerFactory()
                              .CreateLogger<Stripper>();

        _modSharp = sharedSystem.GetModSharp();
        _detour   = sharedSystem.GetHookManager().CreateDetourHook();
        _config   = new StripperConfig(sharpPath, _logger);

        _cvarEnableVerbose = sharedSystem.GetConVarManager()
                                         .CreateConVar("ms_stripper_verbose_enabled",
                                                       false,
                                                       "Enable verbose logging of stripper",
                                                       ConVarFlags.Release)
                             ?? throw new EntryPointNotFoundException("Failed to create conVar 'ms_stripper_verbose_enabled'");

        _sInstance = this;
    }

    public bool Init()
    {
        _modSharp.GetGameData()
                 .Register("stripper.games");

        _detour.Prepare("IWorldRendererMgr::CreateWorldInternal",
                        (nint) (delegate* unmanaged<nint, CSingleWorldRep*, nint>) &CreateWorldInternal);

        if (!_detour.Install())
        {
            return false;
        }

        // The hook is live from here on, so the trampoline cannot wait until PostInit.
        _sTrampoline = (delegate* unmanaged<nint, CSingleWorldRep*, nint>) _detour.Trampoline;

        return true;
    }

    public void PostInit()
    {
        CEntityKeyValues.Init(_modSharp);
        CKeyValues3.Init(_modSharp);

        _modSharp.InstallGameListener(this);
    }

    public void Shutdown()
    {
        _modSharp.GetGameData()
                 .Unregister("stripper.games");

        _detour.Uninstall();

        _modSharp.RemoveGameListener(this);
    }

    int IGameListener.ListenerPriority => 0;
    int IGameListener.ListenerVersion  => IGameListener.ApiVersion;

    public void OnServerInit()
        => _config.Purge();

    public void OnGameInit()
    {
        try
        {
            _config.Load(_modSharp.GetGlobals().MapName);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to load stripper configuration");
        }
    }

    [UnmanagedCallersOnly]
    private static nint CreateWorldInternal(nint pWorldRendererMgr, CSingleWorldRep* pSingleWorld)
    {
        var call = _sTrampoline(pWorldRendererMgr, pSingleWorld);

        if (call == nint.Zero)
        {
            return call;
        }

        if (_sInstance is { _config.HasData: true } stripper)
        {
            stripper.ApplyOverrides(pSingleWorld);
        }

        return call;
    }

    private void ApplyOverrides(CSingleWorldRep* pSingleWorld)
    {
        try
        {
            var world = pSingleWorld->pWorld;

            if (world is null)
            {
                return;
            }

            ref var lumpHandles = ref world->EntityLumps;

            var verbose = _cvarEnableVerbose.GetBool();
            var mapName = _modSharp.GetGlobals().MapName;

            // 실측(2026-08-06): Windows 서버의 프리팹 월드명은 백슬래시("perfab\mako_skybox").
            // 설정 키는 슬래시로 정규화돼 있으므로 룩업 측도 슬래시로 맞춘다.
            var worldName = pSingleWorld->Name.Get().Replace('\\', '/');
            var isMap     = mapName.Equals(worldName, StringComparison.OrdinalIgnoreCase);

            if (lumpHandles.Count is < 0 or > MaxSaneLumpCount || (isMap && lumpHandles.Count == 0))
            {
                _logger.LogError("World {World} reports {Count} entity lumps, nothing was changed. "
                                 + "CWorld::EntityLumps has probably moved in a CS2 update",
                                 worldName,
                                 lumpHandles.Count);

                return;
            }

            _removed = _added = _modified = 0;

            var lumpNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < lumpHandles.Count; i++)
            {
                var handle = lumpHandles.Element(i).Value;

                if (handle is null || handle->m_pLumpData is null)
                {
                    continue;
                }

                var lump     = handle->m_pLumpData;
                var lumpName = lump->pName.Get();

                lumpNames.Add(lumpName);

                if (_config.Lumps.TryGetValue(StripperConfig.GetLumpKey(worldName, lumpName), out var lumpOverrides))
                {
                    ApplyOverrides(lumpOverrides, lump, verbose);
                }

                if (_config.Global is { } global)
                {
                    ApplyOverrides(global, lump, verbose);
                }

                if (_config.GlobalDefault is { } globalDefault
                    && isMap
                    && lumpName.Equals("default_ents", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyOverrides(globalDefault, lump, verbose);
                }
            }

            if (isMap)
            {
                WarnUnusedFiles(mapName, lumpNames);
            }

            if (isMap || _removed + _added + _modified > 0)
            {
                _logger.LogInformation("Applied to {World}: {Removed} removed, {Added} added, {Modified} modified (verbose: {Verbose})",
                                       worldName,
                                       _removed,
                                       _added,
                                       _modified,
                                       verbose);
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to apply stripper overrides");
        }
    }

    // A file named after a lump the map does not have ("default_1ents.jsonc") would otherwise do nothing, silently.
    private void WarnUnusedFiles(string mapName, HashSet<string> lumpNames)
    {
        var prefix = StripperConfig.GetLumpKey(mapName, string.Empty);

        foreach (var (key, file) in _config.Lumps)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !lumpNames.Contains(key[prefix.Length..]))
            {
                _logger.LogWarning("{File} is not used: {Map} has no entity lump with that name", file.Path, mapName);
            }
        }
    }

    private void ApplyOverrides(StripperFile file, CEntityLump* lump, bool verbose)
    {
        try
        {
            ApplyRules(file, lump, verbose);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to apply {File}", file.Path);
        }
    }

    private void ApplyRules(StripperFile file, CEntityLump* lump, bool verbose)
    {
        foreach (var remove in file.Remove)
        {
            for (var j = lump->EntityKeyValues.Size - 1; j >= 0; j--)
            {
                if (!Matcher.DoesEntityMatch(lump->EntityKeyValues.Element(j).Value, remove, out _))
                {
                    continue;
                }

                lump->EntityKeyValues.Remove(j);
                _removed++;

                if (verbose)
                {
                    _logger.LogInformation("Removed\n{e}", remove.RawText);
                }
            }
        }

        foreach (var add in file.Add)
        {
            var kv = CEntityKeyValues.Create(lump->pAllocatorContext, CEntityKeyValues.AllocatorType.External);

            Modifier.Insert(kv, add);

            kv->RefCount++;
            lump->EntityKeyValues.Add(kv);
            _added++;

            if (verbose)
            {
                _logger.LogInformation("Added\n{e}", add.RawText);
            }
        }

        foreach (var modify in file.Modify)
        {
            for (var j = 0; j < lump->EntityKeyValues.Size; j++)
            {
                var kv = lump->EntityKeyValues.Element(j).Value;

                if (!Matcher.DoesEntityMatch(kv, modify.Match, out var matchedConnections))
                {
                    continue;
                }

                if (modify.Delete is { } delete)
                {
                    Modifier.Delete(kv, delete);
                }

                if (modify.Replace is { } replace)
                {
                    Modifier.Replace(kv, replace, matchedConnections);
                }

                if (modify.Insert is { } insert)
                {
                    Modifier.Insert(kv, insert);
                }

                _modified++;

                if (verbose)
                {
                    _logger.LogInformation("Modified\n{m}\n  Deleted\n    {d}\n  Replaced\n    {r}\n  Inserted\n    {i}",
                                           modify.Match.RawText,
                                           modify.Delete?.RawText  ?? "-",
                                           modify.Replace?.RawText ?? "-",
                                           modify.Insert?.RawText  ?? "-");
                }
            }
        }
    }
}

file static unsafe class Matcher
{
    internal static bool DoesEntityMatch(CEntityKeyValues* kv, EntityPattern pattern, out List<int>? matchedConnections)
    {
        matchedConnections = null;

        foreach (var (key, expected) in pattern.Fields)
        {
            var member = kv->FindKeyValuesMember(key);

            if (member == null || !expected.IsMatch(member->GetStringAuto()))
            {
                return false;
            }
        }

        foreach (var connections in pattern.Connections)
        {
            var count = kv->ConnectionDescs.Count;

            if (count == 0)
            {
                return false;
            }

            if (connections.Count == 0)
            {
                continue;
            }

            // StripperCS2 파리티(actions.cpp DoesEntityMatch): 커넥션 중 **하나라도** 조건과
            // 일치하면 엔티티 매치이고, 일치한 커넥션들만 수집한다.
            var found = false;

            for (var i = 0; i < count; i++)
            {
                if (DoesConnectionMatch(in kv->ConnectionDescs[i], connections))
                {
                    (matchedConnections ??= []).Add(i);
                    found = true;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool DoesConnectionMatch(in EntityIOConnectionDescFat desc, List<ConnectionPattern> patterns)
    {
        var output = desc.OutputName;
        var target = desc.TargetName;
        var input  = desc.InputName;
        var param  = desc.OverrideParam;

        foreach (var pattern in patterns)
        {
            if (pattern.IsMatch(output, target, input, param, desc.Delay, desc.TimesToFire))
            {
                return true;
            }
        }

        return false;
    }
}

file static unsafe class Modifier
{
    internal static void Insert(CEntityKeyValues* kv, EntityValues values)
    {
        foreach (var (key, value) in values.Fields)
        {
            kv->AddOrSetKeyValueMemberString(key, value);
        }

        foreach (var connections in values.Connections)
        {
            foreach (var connection in connections)
            {
                kv->AddConnectionDesc(connection.Output!,
                                      EntityIOTargetType.EntityNameOrClassName,
                                      connection.Target!,
                                      connection.Input!,
                                      connection.Param ?? "",
                                      connection.Delay.GetValueOrDefault(),
                                      connection.Limit.GetValueOrDefault(-1));
            }
        }
    }

    // StripperCS2 원본(actions.cpp:197-222)의 replace 동작 구현.
    // 매치된 기존 connection의 필드를 replace.io 값으로 병합(명시되지 않은 필드는 기존값 유지)한 뒤
    // 기존 connection을 제거하고 병합된 값으로 재추가. 일반 키-값은 insert 와 동일하게 설정.
    internal static void Replace(CEntityKeyValues* kv, EntityValues values, List<int>? matchedConnections)
    {
        foreach (var (key, value) in values.Fields)
        {
            kv->AddOrSetKeyValueMemberString(key, value);
        }

        foreach (var connections in values.Connections)
        {
            if (connections.Count == 0 || matchedConnections is null)
            {
                continue;
            }

            // 인덱스 역순 순회: 제거 시 뒤쪽 인덱스가 밀리는 것을 방지(Delete 패턴과 동일).
            for (var n = matchedConnections.Count - 1; n >= 0; n--)
            {
                var index = matchedConnections[n];

                if (index >= kv->ConnectionDescs.Count)
                {
                    continue;
                }

                ref var desc = ref kv->ConnectionDescs[index];

                // replace.io 의 n 번째 connection 으로 병합; 항목이 부족하면 마지막 것을 재사용.
                var replace = connections.Count > n ? connections[n] : connections[^1];

                var output = replace.Output ?? desc.OutputName;
                var target = replace.Target ?? desc.TargetName;
                var input  = replace.Input  ?? desc.InputName;
                var param  = replace.Param  ?? desc.OverrideParam;
                var delay  = replace.Delay  ?? desc.Delay;
                var limit  = replace.Limit  ?? desc.TimesToFire;

                // Adding without removing would leave both the old and the new connection.
                if (!kv->TryRemoveConnectionDesc(index))
                {
                    return;
                }

                matchedConnections.RemoveAt(n);

                kv->AddConnectionDesc(output, EntityIOTargetType.EntityNameOrClassName, target, input, param, delay, limit);
            }
        }
    }

    internal static void Delete(CEntityKeyValues* kv, EntityPattern pattern)
    {
        foreach (var (key, expected) in pattern.Fields)
        {
            var member = kv->FindKeyValuesMember(key);

            if (member != null && expected.IsMatch(member->GetStringAuto()))
            {
                kv->RemoveKeyValues(key);
            }
        }

        foreach (var connections in pattern.Connections)
        {
            for (var i = kv->ConnectionDescs.Count - 1; i >= 0; i--)
            {
                if (Matcher.DoesConnectionMatch(in kv->ConnectionDescs[i], connections)
                    && !kv->TryRemoveConnectionDesc(i))
                {
                    return;
                }
            }
        }
    }
}
