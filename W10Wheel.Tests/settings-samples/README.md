# Samples of the settings file

The .NET, [Java](https://github.com/ykon/w10wheel) and [Rust](https://github.com/ykon/w10wheel.rs) versions share the settings file (`.W10Wheel.json`). These samples are the same in the three repositories, and each version must give the same results for them. Change them here first, then copy the folder to the other two.

Each sample is a folder:

| Folder | Input | Expected |
|---|---|---|
| `migrate/` | The files of an older version (`old/`) | `.W10Wheel.json`, or no file if there is nothing to migrate |
| `read/` | `.W10Wheel.json` | The values used (`expected.json`) |
| `store/` | `.W10Wheel.json` and the changes, made in order (`changes.json`) | The document stored (`expected.json`) |

The default language is `en` and the Windows folder is `C:\Windows`, whatever they are on the computer.

## Comparing

The JSON is compared by its contents:

- The order of the items of an object does not matter, that of an array does.
- `1` and `1.0` are the same in `customAccelMultiplier` and `multipliers`. Any other number must be written the same.

## `expected.json` of `read/`

| Item | |
|---|---|
| `error` | The file is not read: `notRead`, or `newerVersion`. Nothing else is expected |
| `profiles` | All the profiles, by their names |
| `names` | The names of the profiles in the order of the list, if it is tested |
| `find` | The profile found for a name given by the user (`null`: none) |
| `remap` | The common mapping, or `"invalid"` |
| `devices` | The devices that have settings |

An item that is not in `expected.json` has its default value: `settings` only has the settings that are not default. The default lists are empty, but `hscroll` has Explorer.

- `customTable`: its numbers, or the `error` with the `texts` its dialog starts from.
- `remap`: the buttons not in it are not changed.
- `remap` of a device: `common`, `own`, `none`, or `invalid` (not remapped, with a warning).

## `changes.json` of `store/`

| `change` | |
|---|---|
| `setting` | A setting of a profile |
| `customTable` | The numbers of the custom table |
| `reset` | Reset to defaults |
| `addProfile`, `removeProfile` | A new profile copied from another one, and one deleted |
| `addProgram`, `removeProgram` | A program of a list (`programs`, `exclusions`, `hscroll`) |
| `programSetting` | A setting of a program (`null`: not set any more) |
| `scroll` | Whether a device is used for scrolling |
| `removeDevice` | The settings of a device removed |
| `remap`, `deviceRemap` | A mapping applied: the buttons not in it are not changed |
