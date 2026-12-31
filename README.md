# W10Wheel.NET

English | [日本語](README.ja.md)

W10Wheel.NET is a mouse wheel simulator for Windows 10 / 11. It turns the movement of a mouse or trackball into scrolling. You can choose how to scroll: hold a button and move, click a button and then move, or use the keyboard.

It is the .NET (F#) version of W10Wheel. There are also [Java](https://github.com/ykon/w10wheel) and [Rust](https://github.com/ykon/w10wheel.rs) versions. They work in almost the same way and share the settings files.

To build from source, see [DEVELOPMENT.md](DEVELOPMENT.md).

- [Requirements](#requirements)
- [Download](#download)
- [Getting started](#getting-started)
- [Settings](#settings)
- [Triggers](#triggers)
- [Features](#features)
- [How it works](#how-it-works)
- [Using with other software](#using-with-other-software)
- [Troubleshooting](#troubleshooting)
- [Commands](#commands)
- [Settings files](#settings-files)
- [List of settings](#list-of-settings)

## Requirements

A version of Windows 10 / 11 (x64) [supported by .NET 11](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md).

Turn on the Windows option that scrolls inactive windows:

- Windows 11: Settings > Bluetooth & devices > Mouse > "Scroll inactive windows when hovering over them"
- Windows 10: Settings > Devices > Mouse > "Scroll inactive windows when I hover over them"

## Download

Download one of these from the [latest release](https://github.com/ykon/w10wheel.net/releases/latest). The changes in each version are in the [list of releases](https://github.com/ykon/w10wheel.net/releases). **Check for updates** on the About page of the settings tells whether there is a newer version.

| File | |
|---|---|
| `W10Wheel.NET-<version>-setup.exe` | The installer (recommended) |
| `W10Wheel.NET-<version>.zip` | The zip: runs from any folder without installing |
| `W10Wheel.NET-<version>-no-runtime.zip` | The zip without the .NET runtime |

The installer and the first zip include the .NET runtime, so you do not have to install .NET.

Only one of the .NET, Java and Rust versions can run at a time. To switch from another version, exit it first. They also share one auto start registration: if you used **Auto start** in the other version, run the new one as administrator and turn it on again on the General page of the settings.

### Installer

Run `setup.exe`. W10Wheel.NET is installed in Program Files and added to the Start menu (administrator rights are required).

- **Update**: run the new `setup.exe`. The running W10Wheel is closed automatically.
- **Uninstall**: use Settings > Apps in Windows. The auto start registered by W10Wheel is removed too. The [settings files](#settings-files) are kept.
- **Switching from the zip**: exit the zip version of W10Wheel first. If you used **Auto start** there, turn it on again on the General page of the installed W10Wheel to replace the old registration. If W10Wheel is not running as administrator, choose **Restart as administrator** on the same page first.

### Zip

Extract it to any folder and run `W10Wheel.exe`.

- **Update**: exit W10Wheel, then replace the files with the new ones. If you use **Auto start** and extract the new version to another folder, turn it on again in the new one.
- **Uninstall**: turn off **Auto start** if you use it, exit W10Wheel, then delete the folder. The [settings files](#settings-files) are kept.

### Zip without the runtime

It requires the [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0) (x64). You can keep the runtime up to date yourself, with Microsoft Update for example, so you do not have to wait for a new W10Wheel when .NET gets a security fix. If the runtime is missing, `W10Wheel.exe` prompts you to download it.

### SmartScreen

`W10Wheel.exe` and `setup.exe` are not code-signed, so Windows may show "Windows protected your PC" the first time you run them. If you downloaded the file from the release page above, click "More info" and then "Run anyway".

Microsoft Edge may block the download of `setup.exe` as "not commonly downloaded". In the list of downloads, choose "Keep" from the "..." menu next to the file, then click the arrow to the right of "Delete" and choose "Keep anyway". The zip is not blocked this way.

## Getting started

1. Run `W10Wheel.exe`. If it asks whether to restart as administrator, choose **Restart as administrator** (see [Running as administrator](#running-as-administrator)).
2. An icon appears in the notification area of the taskbar (the tray): W10Wheel is running.
3. Hold the right button and move the mouse or the ball: the window under the cursor scrolls. Release the button without moving for a normal right click.

This is the default trigger, RightDrag. Choose another one on the [Trigger page](#triggers) of the settings.

### Tray icon

Right-click the icon to open the menu:

| Item | |
|---|---|
| Settings... | Opens the [settings dialog](#settings) |
| Device Settings... | Opens the dialog for [target devices](#choosing-the-devices) and [button remapping](#button-remapping) |
| Properties | Switches the [settings file](#settings-files). Shown only if you have added settings |
| Pause | Temporarily stops W10Wheel: the mouse and the keyboard work as if it were not running |
| About | Shows the version and can check for updates |
| Exit | Exits W10Wheel |

Double-clicking the icon also toggles **Pause**. The icon is red while paused.

### Running as administrator

A program without administrator rights cannot act on the windows of programs running as administrator, such as Task Manager. To scroll in them too, run W10Wheel as administrator. Button remapping also needs it.

W10Wheel asks at startup when it is not running as administrator. Check **Do not ask again** and choose **Continue anyway** if you do not need it. You can also use **Restart as administrator** on the General page at any time.

If you enter the password of another account to run it as administrator, the settings files of that account are used. If you turn on the auto start then, it is registered for that account too.

### Auto start

To start W10Wheel when you sign in, run it as administrator and turn on **Auto start** on the General page. It then starts as administrator, about 10 seconds after you sign in, without a User Account Control (UAC) prompt. It always starts with the Default [settings file](#settings-files).

- It is registered as a Task Scheduler task. Turning it off deletes the task.
- Only one W10Wheel can run at a time, so if other auto starts of W10Wheel are found (a shortcut in the Startup folder, for example), it offers to delete them.
- As it starts without a confirmation, keep `W10Wheel.exe` in a folder that only administrators can change, such as Program Files. The installer does this.

## Settings

Choose **Settings...** in the tray menu. Changes are applied and saved immediately.

- Each setting has a short explanation. Hover over a switch, a number or a list to see its name in the settings file.
- To find a setting, type its name, part of its explanation or its name in the settings file into the box at the top left (Ctrl+F goes to the box, Esc ends the search).
- Settings that do not apply to your current choices are hidden. For example, Dragged Lock appears when a Drag trigger is chosen.
- **Reset to defaults** resets the settings of the selected settings file, and its lists of Program Settings, Excluded Programs and H-Scroll Compatibility. The language, the numbers of the custom table, the auto start, the target devices and button remapping are kept.
- On Windows 11, the dialogs follow the dark or light mode of Windows. After the mode is changed, close all the open dialogs and open them again. On Windows 10, they are always light.

All the settings are in the [list of settings](#list-of-settings).

## Triggers

A trigger is the button or the key that starts scrolling. Choose it on the Trigger page.

### Mouse triggers

| Trigger | How to scroll | |
|---|---|---|
| LR | Press Left and Right together | Left and right clicks are slightly delayed |
| Left | Press Left, then Right | Only left clicks are delayed |
| Right | Press Right, then Left | Only right clicks are delayed |
| LX1, LX2 | Press Left and X1 (X2) together | Left and X1 (X2) clicks are delayed, right clicks are not |
| RX1, RX2 | Press Right and X1 (X2) together | Right and X1 (X2) clicks are delayed, left clicks are not |
| Middle, X1, X2 | Press the button | The click of the button can no longer be used |
| LeftDrag, RightDrag, MiddleDrag, X1Drag, X2Drag | Hold the button and move | Released without moving, the button sends its click |

X1 and X2 are the side buttons (Back and Forward). The two-button triggers delay a click because they wait for the other button.

### Drag triggers

They scroll only while the button is held.

LeftDrag is for when the left and right buttons are swapped (for left-handed use, for example), with [button remapping](#button-remapping) or another tool. Without the swap, you can no longer drag with the left button, to select text for example.

### Drag trigger options

- **Dragged Lock**: scroll mode stays locked after a drag. Press any button (or any key, with the keyboard trigger on) to end it.
- **Not with**: with a checked key held (Shift, Ctrl, Alt, Win), the button is not a trigger and works as usual. Use it to keep Alt + right drag of another tool, for example.
- **Drag threshold**: a move up to this number of pixels is not a drag, so releasing the button sends a click. Raise it if your clicks turn into drags, for example from a slight move during a quick click or TrackPoint drift.

### Non-Drag triggers

Pressing the trigger starts scroll mode.

- Press the trigger and release it quickly: scroll mode is locked. Move to scroll, and press any button to end it. With the [keyboard trigger](#keyboard-trigger) on, any key ends it too. The button or key that ends it is not sent to the program.
- Or hold the trigger while you scroll, and release it to end. With two buttons, it is easier to release one of them first than to hold both.

Some trackballs switch to a slow mode when Right and X2 are held together for a while. In that case, release them quickly to lock scroll mode, or choose a trigger other than RX2.

### Keyboard trigger

Turn on **Keyboard** on the Trigger page and choose a key. It can be used together with a mouse trigger, or alone if you turn **Mouse** off.

It works like the [non-Drag triggers](#non-drag-triggers): hold the key while you scroll, or release it quickly to lock scroll mode.

The key no longer does its usual work, except over the [excluded programs](#excluded-programs). Choose a key that you do not normally use.

Keys sent by other software are not triggers. This includes keys from password managers and macros, and keys assigned with tools such as PowerToys Keyboard Manager or AutoHotkey.

### Middle click with a trigger

With **Send MiddleClick** on, pressing the trigger Middle, X1 or X2 while holding Shift, Ctrl or Alt sends a middle click.

### Choosing the devices

If you use more than one mouse, trackball or other pointing device, you can choose which ones scroll. Choose **Device Settings...** in the tray menu, and on the **Target Devices** tab, turn off the device that you do not want to scroll with: its buttons are no longer triggers and work as usual.

- Move a device to find it in the list: it is marked **In use**. Wireless ones are often shown by the name of their receiver.
- A device with settings stays in the list as **Not connected** after you unplug it. If you no longer use it, **Delete** removes its settings, including its button remapping.
- Devices of the same model cannot be set separately.
- In scroll mode, the cursor does not move with any of the devices. Any button ends locked scroll mode, even one on a device that is turned off.
- The keyboard trigger works as usual, but it scrolls only with the devices that are turned on.
- When you use two devices at the same time, one may be mistaken for the other.

## Features

### Acceleration

The faster you move, the more it scrolls. It is on by default, with the table M5. You can choose another table on the Accel Table page. Each move is multiplied by the value for the nearest threshold.

| Threshold | 1 | 2 | 3 | 5 | 7 | 10 | 14 | 20 | 30 | 43 | 63 | 91 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| M5 | 1.0 | 1.3 | 1.7 | 2.0 | 2.4 | 2.7 | 3.1 | 3.4 | 3.8 | 4.1 | 4.5 | 4.8 |
| M6 | 1.2 | 1.6 | 2.0 | 2.4 | 2.8 | 3.3 | 3.7 | 4.1 | 4.5 | 4.9 | 5.4 | 5.8 |
| M7 | 1.4 | 1.8 | 2.3 | 2.8 | 3.3 | 3.8 | 4.3 | 4.8 | 5.3 | 5.8 | 6.3 | 6.7 |
| M8 | 1.6 | 2.1 | 2.7 | 3.2 | 3.8 | 4.4 | 4.9 | 5.5 | 6.0 | 6.6 | 7.2 | 7.7 |
| M9 | 1.8 | 2.4 | 3.0 | 3.6 | 4.3 | 4.9 | 5.5 | 6.2 | 6.8 | 7.4 | 8.1 | 8.7 |

These tables are taken from Kensington MouseWorks.

To use a table of your own, click **Edit...** and enter the thresholds and their multipliers. To start from another table, choose it in **Copy from** and click **Copy**. **OK** saves the table and chooses it. The thresholds must be whole numbers of 0 or more in ascending order, without duplicates, and the multipliers must be numbers of 0 or more.

### Inertial Scroll

Turn it on at the Scroll page. When you flick the ball in scroll mode, the scroll goes on after the ball stops and slows down gradually. **Strength** (1-10) sets how long it goes on: the larger, the longer.

It stops when you:

- release the trigger (unless scroll mode is locked)
- click (in locked scroll mode the click also ends the mode, as usual)
- roll the ball the other way

Stopping the ball with your fingers does not stop it. It is not used in Real Wheel Mode.

### Real Wheel Mode

Scrolls a notch at a time, as a real wheel does. Use it for programs that do not respond well to small wheel values, or if you prefer to scroll step by step. The acceleration, the scroll speed and Inertial Scroll are not used in this mode.

**Notch Sound** plays a click for each notch of the vertical scroll. Choose Ratchet, Click or Plastic, and the volume. Some of the clicks are skipped when you scroll fast.

### VH Adjuster

Scrolls in one direction at a time, vertical or horizontal. It is used when Horizontal Scroll is on.

- **Fixed**: keeps the direction of the first move.
- **Switching**: a fast move in the other direction switches to that direction.

### Button remapping

Replaces a mouse button with another one, for example to swap Right and Middle, or to use X1 as Right. It works only while W10Wheel runs as administrator.

Choose **Device Settings...** in the tray menu, and on the **Remapping** tab, check **Enable button remapping**, choose what each button becomes, and click **Apply**. Unlike the other settings, nothing changes until you click **Apply**.

- A button can become Left, Right, Middle, X1 (Back), X2 (Forward) or Disable (does nothing). A blank item keeps the button as it is.
- Keep at least one button that works as Left and one that works as Right. A button used as the Middle, X1 or X2 trigger scrolls, so it cannot work as either. If you later change the trigger so that Left or Right is lost, remapping is paused until you change it back.
- The triggers follow the physical buttons. With the RightDrag trigger and Right and Middle swapped, dragging with Right scrolls, and a click with Right sends a middle click.
- Buttons are also replaced over the excluded programs, but not while paused.
- Clicks sent by other software and by Send MiddleClick are not remapped.

#### Remapping each device

All the devices use the **Common mapping** at first. To change this for a device, choose it in **Device**, and then in **Remapping**:

- **Own mapping**: only what you choose for this device. It starts as a copy of the common mapping.
- **No remapping**: its buttons stay as they are.

**Apply** saves the changes for all the devices at once. To remap one device only, leave the common mapping blank and choose **Own mapping** for that device.

- Each device needs its own Left and Right. Do not assign them only to buttons that the device does not have: you would not be able to click with it.
- If the trigger takes the Left or Right of a device's own mapping, only the remapping of that device is paused.
- See [Choosing the devices](#choosing-the-devices) for how to find a device in the list. Devices of the same model cannot be set separately.

If a wrong setting makes the buttons hard to use, double-click the tray icon to pause W10Wheel. The original buttons work while it is paused.

### Program settings

The scroll can work differently in some programs. You can lower the speed only in a program that scrolls too fast, for example, or turn off the horizontal scroll only where it gets in the way.

Add a program on the Program Settings page and select it in the list: its settings are shown below. You can change Horizontal Scroll, the vertical and the horizontal scroll speed, Inertial Scroll and Real Wheel Mode. A setting left at **Global setting** follows the other pages.

- What counts is the window under the cursor when the scroll starts. The settings do not change until the scroll ends.
- **Add from Window...** is the surest way to add a program: the file you start and the program that shows the window can be different (`soffice.exe` and `soffice.bin` of LibreOffice, for example). Otherwise programs are added as in [Excluded programs](#excluded-programs).
- W10Wheel does not scroll in a program that is also in the list of excluded programs.
- The finer settings, such as **Vertical move per notch** and the **Strength** of Inertial Scroll, are the same in all programs.

### Excluded programs

W10Wheel does not scroll over the windows of the programs on the Excluded Programs page. The triggers work there as normal buttons and keys. What counts is the window under the cursor when you press the trigger.

- **Add from Window...** lists the open windows and adds the program of the one you choose. Type in **Filter** to narrow the list. UWP apps such as Calculator, and packaged apps such as Windows 11 Notepad, are added by their app ID, so they stay excluded after an update.
- **Browse...** adds a program (`.exe`) by its path. The path must be the real one: a path through a junction, a symbolic link or a `subst` drive (the `current` folder of Scoop, for example) does not match.
- A warning icon marks an entry that is not found, because the program was uninstalled or moved, for example.

### H-Scroll Compatibility

Some programs do not scroll with a horizontal wheel, such as the file list of Explorer. In the programs on the H-Scroll Compatibility page, W10Wheel moves the horizontal scroll bar of the window instead. Explorer is in the list by default. Programs are added as in [Excluded programs](#excluded-programs).

- It is used when Horizontal Scroll is on.
- In a window with no horizontal scroll bar, or with several (one for each pane, for example), the horizontal wheel is sent as usual.
- The amount follows the Windows setting for the horizontal wheel (the number of characters to scroll) and the settings of W10Wheel such as the acceleration and the scroll speed.
- For a program running as administrator, W10Wheel must run as administrator too.
- The "Open" and "Save As" dialogs of another program belong to that program, not to Explorer. To use it there, add that program.

## How it works

W10Wheel registers a mouse [hook](https://learn.microsoft.com/en-us/windows/win32/winmsg/about-hooks), a feature of Windows that lets a program receive the mouse input before other programs do.

1. When you press the trigger, W10Wheel intercepts the press before it reaches the program under the cursor, and starts scroll mode.
2. In scroll mode, the cursor stays where it is. W10Wheel reads the movement of the mouse or the ball instead.
3. It usually turns the movement into wheel input and sends it to Windows, as if you had turned a real wheel.

This explains why:

- W10Wheel cannot scroll the windows of programs running as administrator unless it runs as administrator too: Windows does not allow it.
- It can conflict with other software that uses a mouse hook: the one that gets the input first decides what the others see.

W10Wheel does not install a driver. A keyboard hook is used only when the keyboard trigger is on. Both hooks are removed while W10Wheel is paused. Your input is neither recorded nor sent over the network.

## Using with other software

### Similar software

Do not run WheelBall, Nadesath or other wheel simulators at the same time. They conflict with W10Wheel, and the mouse may stop responding.

### Mouse drivers and utilities

Logitech SetPoint works in most environments, also when it switches the buttons. Software that works as a driver is probably safe. WizMouse can also be used.

### X-Mouse Button Control and other remapping tools

If such a tool gets the input before W10Wheel, the mouse triggers may stop working. W10Wheel sees its remapped buttons as input from another program and ignores them.

By default, W10Wheel makes itself the first to get the input again after a resume from sleep or an unlock. If the triggers stop working at another time, turn **Pause** on and off.

If you want a tool started later to get the input first instead, turn off **Install the hooks again after a resume or an unlock** on the General page.

### PowerToys Grab and Move

Grab and Move (Alt + left drag moves a window, Alt + right drag resizes it) conflicts with the LeftDrag and RightDrag triggers. Use one of these:

1. In W10Wheel, check Alt in **Not with** on the Trigger page. In PowerToys, turn off "Prevent Alt from activating the window menu after a drag or resize operation" (under "Activation modifier key" in "Behavior").
   - Some programs then show their window menu when you release Alt.
   - This does not work if the modifier key of Grab and Move is Win, or if W10Wheel remaps the button.
2. In W10Wheel, turn off **Install the hooks again after a resume or an unlock**. Then start PowerToys after W10Wheel (with a delay in Task Scheduler, for example), or turn Grab and Move off and on again after W10Wheel has started.
   - Turn Grab and Move off and on again after you end Pause, too.

### Browser autoscroll

With the MiddleDrag trigger, a click of the middle button without moving may start the autoscroll of the browser. To turn it off:

- **Firefox**: turn off "Use autoscrolling" in Settings > General > Browsing.
- **Chrome**, **Edge** and other Chromium-based browsers: use an extension such as [Disable AutoScroll](https://chromewebstore.google.com/detail/disable-autoscroll/ggakmjgkpoeoiicikoohgojkoehmnhdc) ([GitHub](https://github.com/Slackwise/disable-autoscroll-webextension)).

## Troubleshooting

### It does not scroll in some windows

The program may be running as administrator. See [Running as administrator](#running-as-administrator). Also check that it is not in the list of [excluded programs](#excluded-programs).

If only inactive windows do not scroll, check the Windows option that scrolls inactive windows (see [Requirements](#requirements)).

If the triggers do not work in any window, check that the device is on in [Target Devices](#choosing-the-devices). Otherwise, another program may be taking the input first. Turn **Pause** on and off, and see [Using with other software](#using-with-other-software).

### It does not scroll horizontally

By default, only a fairly fast move scrolls horizontally, so that it does not disturb the vertical scroll. To scroll with slow moves too, lower **Horizontal scroll threshold** on the Scroll page. If that makes the vertical scroll hard to use, try the [VH Adjuster](#vh-adjuster).

If only some programs do not scroll horizontally, try [H-Scroll Compatibility](#h-scroll-compatibility).

### Scroll mode does not end

Hold **Esc** and click. This resets the state and ends scroll mode.

### The mouse or the keyboard does not respond

1. Press **Ctrl+Alt+Delete** and open Task Manager. In most cases, this alone restores control. If not, try it a few times.
2. If it still does not work, find W10Wheel in Task Manager and end it.

If W10Wheel was running together with WheelBall or similar software, it may be impossible to end it. Restart Windows in that case.

### Reporting a problem

Please open an [issue](https://github.com/ykon/w10wheel.net/issues). Suggestions are welcome too.

If you do not have a GitHub account, you can also use [email](mailto:ykon0x1@gmail.com) or [X](https://x.com/ykon0x1).

## Commands

Run `W10Wheel.exe` with one of these to control the W10Wheel already running:

| Command | |
|---|---|
| `--sendPause [true\|false\|toggle]` | Turns Pause on (`true`, or no value) or off (`false`), or switches between them (`toggle`) |
| `--sendReloadProp` | Reads the settings file again |
| `--sendLoadProp <name>` | Switches to the settings of that name |
| `--sendInitState` | Resets the state, as Esc + click does |
| `--sendExit` | Exits W10Wheel |

The exit code is 1 if no running W10Wheel received the command. Administrator rights are not needed, even if W10Wheel is running as administrator.

The exit code of `--sendLoadProp` is also 1 if there are no settings of that name or W10Wheel cannot switch now. 0 means that the command was accepted, even if you then cancel the confirmation or the file cannot be read.

`--sendExit` waits up to 5 seconds until W10Wheel has exited, so you can usually start it again right after. If it takes longer, the exit code is still 0, but starting W10Wheel right away may show an error that it is already running.

Run `W10Wheel.exe <name>` to start with the settings of that name (see below). Without a name, it always starts with Default.

## Settings files

W10Wheel keeps its settings in files in your user folder (`%USERPROFILE%`), not in the registry. Click **Open Dir** in the settings dialog to open the folder. The files are created as needed when you change the settings.

The files are not removed when you uninstall W10Wheel: delete the `.W10Wheel.*` files there if you no longer need them.

You can keep several sets of settings and switch between them with **Properties** in the settings dialog. **Add** makes a new set from the current one. **Delete** deletes the selected set (Default cannot be deleted).

You can also switch with **Properties** in the tray menu, or with `W10Wheel.exe --sendLoadProp <name>`. Register the command in a program such as AutoHotkey to switch with a hotkey. The name of the default settings is `Default`. You cannot switch while a confirmation or another window is open over the settings dialog.

| | Default | A set named `Test` |
|---|---|---|
| Settings | `.W10Wheel.properties` | `.W10Wheel.Test.properties` |
| Program settings | `.W10Wheel.programs` | `.W10Wheel.Test.programs` |
| Excluded programs | `.W10Wheel.exclusions` | `.W10Wheel.Test.exclusions` |
| H-Scroll Compatibility | `.W10Wheel.hscroll` | `.W10Wheel.Test.hscroll` |
| Button remapping | `.W10Wheel.remap` | (shared by all the sets) |
| Device settings | `.W10Wheel.devices` | (shared by all the sets) |

A name cannot start with `--`, have spaces at either end or characters not allowed in file names, or be `Default` (case-insensitive).

### Editing the files

The files are text files in UTF-8. After editing one while W10Wheel is running, click **Reload** in the settings dialog or run `W10Wheel.exe --sendReloadProp`. `.W10Wheel.remap` and `.W10Wheel.devices` are the exceptions: they are read again only when W10Wheel is restarted.

- **`.properties`**: `name=value` on each line, with the names in the [list of settings](#list-of-settings). In an existing file, W10Wheel writes only the settings you change in the dialogs, so your other lines and comments (after `#`) are kept.
- **`.programs`**: for each program, a line with the program between `[` and `]`, and under it the settings to change as `name=value`. The program is written as in `.exclusions`. The names are `horizontalScroll`, `verticalScrollSpeed`, `horizontalScrollSpeed`, `inertialScroll` and `realWheelMode`, with the same values as in `.properties`. A setting that is not written follows the global setting. Comments cannot be used.

  ```
  [C:\Program Files\LibreOffice\program\soffice.bin]
  verticalScrollSpeed=50
  horizontalScroll=false
  ```

- **`.exclusions`** and **`.hscroll`**: one program on each line, the full path of an `.exe` or `aumid:` followed by the ID of an app (AUMID). Comments cannot be used. Without a `.hscroll` file, only Explorer is in the list. An empty one means no program.
- **`.remap`**: `name=value` on each line too, with `enabled` (`true` / `false`), and `left`, `right`, `middle`, `x1` and `x2` with what the button becomes: `NoChange`, `Left`, `Right`, `Middle`, `X1`, `X2` or `Disabled`. If a value is not valid, or no button is left for Left or Right, remapping is off. **Apply** on the Remapping tab writes the whole file again, so comments are not kept.
- **`.devices`**: for each device with settings of its own, a line with its hardware ID between `[` and `]` (the ID shown on the Target Devices tab), and its settings under it. Comments cannot be used.
  - `scroll=false`: not used for scrolling.
  - `remap=own` or `remap=none`: its own mapping, or no remapping. If not written, the common mapping is used.
  - `left`, `right`, `middle`, `x1` and `x2`: what the button becomes with `remap=own`, as in `.remap`. A button that is not written stays as it is. If a value is not valid, or no button is left for Left or Right, the device is not remapped.

## List of settings

The settings by page of the settings dialog, with their names in the `.properties` file. A setting without other values listed is `true` or `false`.

[Auto start](#auto-start), registered in Task Scheduler, is not listed here, nor are Target Devices, Program Settings, Excluded Programs, H-Scroll Compatibility and button remapping, which have files of their own.

### General

| Setting | Name in the file | Values | Default | |
|---|---|---|---|---|
| Language | `uiLanguage` | `en`, `ja` | The language of Windows | The language of the menu and the dialogs |
| Priority | `processPriority` | `High`, `AboveNormal`, `Normal` | `AboveNormal` | The priority of the process of W10Wheel |
| Ask to restart as administrator at startup | `adminCheck` | | `true` | Asks when W10Wheel is not running as administrator |
| Install the hooks again after a resume or an unlock | `reinstallHooks` | | `true` | Keeps the triggers working after a resume from sleep or an unlock. See [Using with other software](#using-with-other-software) |

### Trigger

| Setting | Name in the file | Values | Default | |
|---|---|---|---|---|
| Mouse | `firstTrigger` | See below | `RightDragTrigger` | The [mouse trigger](#mouse-triggers) |
| Send MiddleClick | `sendMiddleClick` | | `false` | Shift, Ctrl or Alt + the trigger sends a middle click (Middle, X1, X2) |
| Dragged Lock | `draggedLock` | | `false` | Scroll mode stays locked after a drag (Drag triggers) |
| Not with | `ignoreDragWithShift`, `ignoreDragWithCtrl`, `ignoreDragWithAlt`, `ignoreDragWithWin` | | `false` | The button is not a trigger while the key is held (Drag triggers) |
| Keyboard | `keyboardHook` | | `false` | Uses a key as a trigger |
| Trigger key | `targetVKCode` | See below | `VK_NONCONVERT` | The key of the keyboard trigger |
| Simultaneous press time | `pollTimeout` | 50-500 (ms) | `200` | How long a two-button trigger waits for the other button |
| Scroll mode lock time | `scrollLocktime` | 150-500 (ms) | `200` | A trigger released within this time locks scroll mode (non-Drag triggers and the keyboard trigger) |
| Drag threshold | `dragThreshold` | 0-500 (pixels) | `3` | Not a drag while the total move since the press is up to this (Drag triggers). The horizontal and the vertical moves are added up separately |

The values of `firstTrigger` are the names of the triggers followed by `Trigger`: `LRTrigger`, `LeftTrigger`, `RightTrigger`, `MiddleTrigger`, `X1Trigger`, `X2Trigger`, `LeftDragTrigger`, `RightDragTrigger`, `MiddleDragTrigger`, `X1DragTrigger`, `X2DragTrigger`, `LX1Trigger`, `LX2Trigger`, `RX1Trigger`, `RX2Trigger`, and `NoneTrigger` (no mouse trigger).

The values of `targetVKCode`: `VK_TAB`, `VK_PAUSE`, `VK_CAPITAL` (Caps Lock), `VK_CONVERT` (Henkan), `VK_NONCONVERT` (Muhenkan), `VK_PRIOR` (Page Up), `VK_NEXT` (Page Down), `VK_END`, `VK_HOME`, `VK_SNAPSHOT` (Print Screen), `VK_INSERT`, `VK_DELETE`, `VK_LWIN`, `VK_RWIN`, `VK_APPS` (Application), `VK_NUMLOCK` (Num Lock), `VK_SCROLL` (Scroll Lock), `VK_LSHIFT`, `VK_RSHIFT`, `VK_LCONTROL`, `VK_RCONTROL`, `VK_LMENU` (Left Alt), `VK_RMENU` (Right Alt).

### Scroll

| Setting | Name in the file | Values | Default | |
|---|---|---|---|---|
| Cursor Change | `cursorChange` | | `true` | Changes the cursor in scroll mode |
| Horizontal Scroll | `horizontalScroll` | | `true` | Scrolls horizontally too |
| Reverse Vertical Scroll | `reverseScroll` | | `false` | Reverses the direction of the vertical scroll |
| Reverse Horizontal Scroll | `reverseHorizontalScroll` | | `false` | Reverses the direction of the horizontal scroll |
| Swap Scroll (V.H) | `swapScroll` | | `false` | Swaps the vertical and the horizontal scroll |
| Vertical scroll speed | `verticalScrollSpeed` | 10-200 | `100` | The speed of the vertical scroll (%) |
| Horizontal scroll speed | `horizontalScrollSpeed` | 10-200 | `100` | The speed of the horizontal scroll (%) |
| Inertial Scroll | `inertialScroll` | | `false` | Keeps scrolling after a flick of the ball |
| Strength | `inertialScrollStrength` | 1-10 | `5` | How long it goes on (the larger, the longer) |
| Vertical scroll threshold | `verticalThreshold` | 0-500 | `0` | A vertical move up to this does not scroll |
| Horizontal scroll threshold | `horizontalThreshold` | 0-500 | `75` | A horizontal move up to this does not scroll. If it is too small, the vertical scroll becomes hard to use |

If `reverseHorizontalScroll` is not in the file, or its value is not valid, it is the same as `reverseScroll`.

The thresholds are compared with each move that the mouse reports, not with the total. A slow move is reported in small steps, so it is less likely to exceed them. These two thresholds are not used while VH Adjuster is on.

### Accel Table

| Setting | Name in the file | Values | Default | |
|---|---|---|---|---|
| Enabled | `accelTable` | | `true` | Uses the [acceleration](#acceleration) |
| M5 ... M9 | `accelMultiplier` | `M5`, `M6`, `M7`, `M8`, `M9` | `M5` | The table |
| Custom Table | `customAccelTable` | | `false` | Uses your own table instead |
| Edit... | `customAccelThreshold`, `customAccelMultiplier` | Numbers separated by `,` | None | The thresholds and the multipliers of your own table (the same number of each) |

### Real Wheel Mode

| Setting | Name in the file | Values | Default | |
|---|---|---|---|---|
| Enabled | `realWheelMode` | | `false` | Uses [Real Wheel Mode](#real-wheel-mode) |
| Wheel delta | `wheelDelta` | 10-500 | `120` | The wheel value of a notch (120 for a standard mouse) |
| Vertical move per notch | `vWheelMove` | 10-500 | `60` | The vertical move that makes a notch |
| Horizontal move per notch | `hWheelMove` | 10-500 | `60` | The horizontal move that makes a notch |
| Quick first response | `quickFirst` | | `false` | Sends the first notch at once. When off, it is sent after half of the move |
| Quick turn response | `quickTurn` | | `false` | Sends a notch at once when you turn back. When off, it is sent after half of the move |
| Notch Sound | `notchSound` | | `false` | Plays a click for each notch of the vertical scroll |
| Sound | `notchSoundType` | `Ratchet`, `Click`, `Plastic` | `Ratchet` | The kind of the click |
| Notch sound volume | `notchSoundVolume` | 1-100 | `50` | The volume of the click |

### VH Adjuster

| Setting | Name in the file | Values | Default | |
|---|---|---|---|---|
| Enabled | `vhAdjusterMode` | | `false` | Uses the [VH Adjuster](#vh-adjuster) |
| Fixed / Switching | `vhAdjusterMethod` | `Fixed`, `Switching` | `Switching` | How the direction is decided |
| Prefer vertical first | `firstPreferVertical` | | `true` | Prefers vertical for the first direction: horizontal only if the horizontal move is more than twice the vertical one |
| First direction threshold | `firstMinThreshold` | 1-10 | `5` | The first direction is decided by a move above this |
| Switching threshold | `switchingThreshold` | 10-500 | `50` | A move above this changes the direction (Switching) |

These two thresholds are also compared with each move that the mouse reports.

## License

[The MIT License](License.txt)
