# You Must Enable "ms_entity_io_enhancement" !!!


# StripperSharp

A C# port of [Striper:Source](https://github.com/alliedmodders/stripper-source) & [StripperCS2](https://github.com/Source2ZE/StripperCS2) powered by [ModSharp](https://github.com/Kxnrl/modsharp-public).

## Document

- [Wiki](https://github.com/fyscs/cs2/blob/master/.fys/Stripper.md)  
- [StripperCS2 Doc](https://github.com/Source2ZE/StripperCS2/blob/master/README.md)

## Note

~~- Please use valid ``RFC 7159``/``ECMA-262`` JSON format, duplicate keys will not work.~~
- For StripperCS2 compatibility, ``replace`` is always enabled.  
- Support both ``remove`` and ``filter``.
- Remove TargetType and make it default to ``EntityNameOrClassName``.
- ``global.jsonc`` for every entity lump, ``global_default.jsonc`` only for default_ents lump.  
- Both the array style and the single object style of StripperCS2 are supported.
- Configuration lives in `game/sharp/stripper` (`global.jsonc`, `global_default.jsonc`, `maps/<map>/<lump>.jsonc`). Letter case of these names does not matter, also on Linux.
- A mistake in a file only skips the affected rule or value and is logged as a warning with the file name.
- After each map load the log shows what was loaded and applied, e.g. `Applied to ze_2049: 2 removed, 7 added, 4 modified`.

## ConVars

- ``ms_stripper_verbose_enabled``: Enabled verbose logging, default: ``false``.  
  Set it in `server.cfg`: that file runs on every map load, so a value typed in the console is lost if `server.cfg` sets it too.

## Installation

- Download file from latest [Release](https://github.com/Tsukasa-Nefren/StripperSharp/releases/latest)
- Extract files to `game/sharp` and merge into `gamedata` and `module` folder.
