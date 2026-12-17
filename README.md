# AudioMix

AudioMix is a small Windows tool for a chat mix: one output device carries your voice chat (Teamspeak, Discord and the like), the other one carries the game audio. AudioMix links the two volumes in opposite directions, so a single slider decides whether you hear more of the chat or more of the game.

```
Volume of device 2 = 100 % - volume of device 1
```

If device 1 is at 30 %, device 2 runs at 70 %. The program reacts to every volume change from the outside, so you can simply use the normal Windows volume slider (or the volume keys and knobs on your keyboard, PC, sound card,...) for device 1. No dedicated mixer hardware needed. If you like, muting device 1 also syncs to device 2, while device 2 can still be separately muted (to mute voicechat while keeping game audio live, for example).

AudioMix runs without a main window in the notification area of the taskbar.

## Requirements

- Windows 10 or 11
- .NET 10 Desktop Runtime
- Two playback devices, see [Hardware setup](#hardware-setup)

## Usage

On the first start the settings window opens. There you choose

- device 1 (leading), select main audio playback device (game audio),
- device 2 (opposing), select chat audio device (e.g. Teamspeak or Discord),
- a minimum volume for each device, switched on separately per device (optional, see [Minimum volume](#minimum-volume)),
- whether muting should be mirrored,
- whether AudioMix should start with Windows.

Changes take effect immediately, there is no save button. The two devices have to be different.

Below the device selection, a line shows the range both devices currently move in, for example `Device 1: 20 % → 100 %, device 2: 100 % → 10 %`. It updates as soon as you change a minimum volume or switch it on or off. Without a minimum, the range of that device ends at 0 %.

If you close the window, AudioMix keeps running in the tray. Double-click the icon or use "Settings ..." in the context menu to open it again, "Enabled" switches the linking on and off, and "Exit" quits the program. If you start AudioMix a second time, the window of the running instance opens instead.

With "Autostart on startup as background application" the program adds itself to the autostart of the current user (no administrator rights needed) and then starts without a window in the tray.

If one of the devices is not connected at the moment, for example a Bluetooth headset, AudioMix waits and carries on by itself as soon as the device is back.

## Minimum volume

Each device can get its own minimum volume (0 - 90 %), switched on with the check box next to it. Both are off by default, and you can use just one of them. The value is kept while the check box is off. This way turning the knob can never fade the game or the chat out completely.

The volume control of device 1 stays your "knob" (volume keys, a hardware knob, the Windows slider, ...). Its usable range reaches from its minimum up to 100 %. This range is stretched over the whole range of device 2, which runs the opposite way from 100 % down to its own minimum:

```
position   = (volume 1 - minimum 1) / (100 % - minimum 1)
volume 2   = minimum 2 + (1 - position) * (100 % - minimum 2)
```

Example with a minimum of 20 % for device 1 and 10 % for device 2:

| Knob (volume of device 1) | Device 1 | Device 2 |
| ------------------------- | -------- | -------- |
| 20 % or lower             | 20 %     | 100 %    |
| 60 %                      | 60 %     | 55 %     |
| 100 %                     | 100 %    | 10 %     |

So the knob still sweeps the complete mix from "only device 2" to "only device 1", and neither device drops below its minimum. If the knob is turned below the minimum of device 1, AudioMix puts the volume of device 1 back to that minimum.

Only one device with a minimum works the same way. With a minimum of 20 % for device 1 and none for device 2, device 2 is at 100 % while device 1 is at 20 %, and at 0 % when device 1 is at 100 %: its full range is spread over the 80 % that device 1 can move in (60 % on device 1 = 50 % on device 2).

With both minimums off (or at 0 %) nothing changes: volume of device 2 = 100 % - volume of device 1. Muting is not affected by the minimum volumes.

## Hardware setup

AudioMix adjusts the volume of two separate playback devices, so game and chat each need their own output. That also means you hear them on two different devices. If you want both on the same headset, you have to bring the two outputs together again with a Y-splitter cable (two plugs in, one plug out for the headset).

AudioMix was developed with an external sound card like the Sound BlasterX G6 in mind, combined with the onboard audio of the mainboard: one carries the game audio, the other one the chat, and a Y-splitter merges both into the headset.

## Settings

Settings are stored in `%AppData%\AudioMix\settings.json`. If you delete the file, AudioMix starts with its default values again.

## License

AudioMix is licensed under the [GNU General Public License v3.0](LICENSE). Everyone may use, modify and share the code, but modified versions have to be released as open source under the GPL as well.

## App Icon

The application icon is part of the Small Flat Vectors icon pack and is distributed under the CC0 1.0 Universal license (public domain dedication).
