# Display Switcher

Display Switcher is a portable Windows utility for saving and switching display and sound setups. Use it to move between a laptop, desk monitors, a TV, or any combination of screens.

[Download DisplaySwitcher.exe](https://github.com/baam28/display-switcher/releases/latest/download/DisplaySwitcher.exe) · [Release notes](https://github.com/baam28/display-switcher/releases/latest)

- Start with two profiles and add more as needed. Each profile can save its own screens, display layout, sound output, and direct hotkey.
- Arrange monitors with snap guides and pixel rulers, then check their alignment with a live ruler across active screens.
- Switch from the app, the system tray, a keyboard shortcut, or the command line. Profiles 1 and 2 can also launch apps such as Steam Big Picture.

Run `DisplaySwitcher.exe` on the Windows 10 or 11 PC connected to your displays. Keep it in a permanent folder if you use desktop shortcuts or start it with Windows.

**Upgrading from PC–TV Switcher?** Exit the running copy from the tray. Your existing PC and TV profiles carry over as Profile 1 and Profile 2, along with your apps and settings. To keep using shortcuts that point to `TVMode.exe`, rename the new executable to `TVMode.exe` and replace the old file in the same folder. If you use the new filename, update your shortcuts or create new ones in the setup wizard. Opening the new copy updates the startup path if **Start with Windows** is enabled.

## Set up your display profiles

Connect and turn on the displays you want to use. On a fresh setup, the wizard opens when you launch the app. You can also open it from **Settings → Setup wizard**.

1. Arrange your screens in Windows and choose a sound output. Select **Capture setup**.
2. Select the displays to use in Profile 2. **Identify** shows matching numbers on screens that are already on. Use **Refresh** after connecting a display.
3. Choose **Test setup**. If you can see the wizard after the switch, select **I can see this** within 15 seconds. If the screen stays blank, wait for the previous display setup to return.
4. Choose the sound output for Profile 2. Use **Refresh** if an output takes a moment to appear. Select **Test sound output** and play something to check it.
5. Optionally enable **Create three desktop shortcuts** for **Profile 1**, **Profile 2**, and **Profile 2 without apps**. Choose **Finish and save** to save both profiles and return to your previous setup.

### Manual setup

1. Select a profile tab, then tick the screens it should turn on under **Screens to turn on**. Switching profiles turns off displays outside the selected profile.
2. Choose a sound output for each profile, or select **Don't change** to keep the current Windows output.
3. Arrange the displays in **Windows Settings → System → Display**, select the profile in Display Switcher, and click **Capture current layout**. Saved layouts include the active screens, resolution, refresh rate, rotation, arrangement, and the main display. Select **Forget** to use the layout Windows remembers for that set of screens. Windows manages scaling and HDR separately.

### NVIDIA Surround

Configure your Surround group in NVIDIA's display settings. With Surround enabled, select your gaming profile in Display Switcher and click **Capture current layout**. Disable Surround in NVIDIA's settings, arrange your extended desktop, and capture that layout in a separate profile. Switching between the two profiles restores the captured Surround state before applying the display layout.

This uses the Surround group already configured in the NVIDIA driver. If the driver refuses the switch, use NVIDIA's display settings to enable or disable Surround.

### Arrange multiple screens

Select at least two screens in a profile and click **Arrange screens**. Drag the numbered screens to match your desk setup. Nearby edges and centers snap into alignment, and each screen needs to share an edge with another screen. Use **Align in a row** to place them side by side. With the arrangement focused, press **Space** to select the next screen, then use the arrow keys to move it. Hold **Shift** for smaller adjustments.

Click **Save positions**, then switch to the profile or reapply it. The arrangement applies when all of its screens are connected. **Forget** clears both saved positions and the captured layout.

The rulers above and beside the diagram show pixel coordinates relative to the reference screen named in the dialog. The selected screen's edge guides and **X / Y** readout update as you drag it.

To check how the arrangement lines up on your actual displays, turn on at least two screens in the profile and click **Show live ruler**. Move the pointer to position the guide. Press **H** for a horizontal ruler, **V** for a vertical ruler, and **Space** to pin or unpin it. Press **Esc** to close the ruler and return to the diagram.

### Add more profiles

Select **Add profile** in the main window. To browse profiles, drag the scrollbar, scroll over the tabs, or use the arrow keys while a tab is focused. Selecting a tab opens its settings. Click **Switch to this profile** when you're ready to apply it.

On any profile, select **Set hotkey** or **Edit hotkey**, click the shortcut field, and press a combination such as **Ctrl+Alt+1**. The shortcut switches directly to that profile. Use **Clear hotkey** to remove it.

To rename the selected profile, click **Rename**. Clear the name to restore its default label. Command-line commands continue to use the original profile number.

To delete an additional profile, select it, click **Delete profile**, and confirm. Deleting a profile also removes its shortcut. New profiles use the lowest available number, so the next profile you add can reuse a deleted number. Profiles 1 and 2 are used by the setup wizard and stay available.

## Switch profiles

| What you want to do | How |
| --- | --- |
| Cycle through profiles | Press **Ctrl+Alt+T**. With more than two profiles, the hotkey cycles in numerical order and skips profiles with no connected screens. Change the shortcut under **Settings → Cycle profiles hotkey**. |
| Pick a profile directly | Select a profile tab and click **Switch to this profile**, or select a profile in the tray menu. Profiles 3 and up are under **Additional profiles** in the tray. |
| Apply Profile 2 without launching apps | Choose **Profile 2 without apps** in the tray menu or use its desktop shortcut. |

**Profile 2 without apps** applies the display and sound settings and leaves running apps alone. The usual per-app close settings apply when you return to Profile 1.

When you switch to Profile 2 or higher, **Keep this setup?** appears with a 15-second countdown. Select **Keep**, press **Enter**, or press the hotkey again to confirm. Select **Go back**, press **Esc**, or let the countdown run out to restore your previous screens and sound output. You can turn this prompt off under **Settings → Confirm switches to secondary profiles**. The prompt applies to desktop shortcuts as well. Terminal commands apply the switch directly.

Desktop shortcuts send the switch to the running tray app, or start it in the tray and then switch.

Closing the window or pressing **Esc** keeps the app available in the tray. Right-click the tray icon and select **Exit** to quit. Enable **Start with Windows** in Settings to keep the hotkey available after signing in.

Use **Settings → Dark mode** to switch between dark and light. Display Switcher follows the Windows app theme until you use the switch.

## Launch apps in Profile 1 or Profile 2

1. Select the profile that should open the app and go to its **Apps** tab. Click **Add app**, then choose an installed preset such as **Steam Big Picture**, or select **Choose another app…** to search the Start menu or browse for an executable.
2. Each app has two switches. The line under its name shows its settings, such as *Opens in Profile 2 · closes in Profile 1*.
   - Turn off **Open on switch** to keep an app in the list without opening it automatically.
   - Enable **Close on return** to ask Display Switcher to close the instances it started when you switch to the other profile. This gives supported desktop apps a chance to prompt you to save. The switch is disabled for Store apps and web links.
3. Use the pencil button to open **Start options**. Supported desktop apps can take arguments such as `--fullscreen`. Any listed app can wait for a screen in its profile to become the main display, for the selected sound output to become the Windows default, or for both. If a selected check is still pending after 12 seconds, the app is skipped and the switch status explains why. The audio check is inactive when the profile's sound output is set to **Don't change**.

With **Close on return** enabled for Steam Big Picture, switching to the other profile exits Big Picture. If Display Switcher started Steam, it asks Steam to shut down as well.

## Troubleshooting

| What you see | What to check |
| --- | --- |
| A display is missing or marked **NOT CONNECTED** | Turn it on, check the input and cable, then select **Refresh** or press **F5** in the main window. If some profile displays are disconnected, Windows chooses a layout for the connected ones. If none are connected, the switch stops and keeps the current setup. |
| A monitor or TV has picture but no sound | Switch to the profile, refresh the output list, and select the display's audio output in that profile's settings. Some outputs appear only after the display is active. |
| An app opens on the wrong screen or uses the wrong audio output | Check the main display and sound output for Profile 2, then enable the appropriate wait checks under the app's **Start options**. |
| The laptop refresh rate differs from the saved layout | **Laptop refresh rate follows charger / battery** is enabled by default. Turn it off in Settings to keep the laptop refresh rate from the saved layout. |
| A hotkey is already in use | Choose another combination in the profile's **Edit hotkey** dialog or under **Settings → Cycle profiles hotkey**. |
| The screens stay black after switching to Profile 2 or higher | Wait for the 15-second countdown or press **Esc** to restore your previous screens. Then check the input on each display. |
| **Couldn't switch** appears | Check the message for the reason, such as a locked screen, a UAC prompt, or a display that's still waking up. Failed display switches are logged to `%APPDATA%\TVMode\switch.log`. |

## Command line

Run these PowerShell commands from the folder containing `DisplaySwitcher.exe`.

```powershell
.\DisplaySwitcher.exe profile1
.\DisplaySwitcher.exe profile2
.\DisplaySwitcher.exe profile2-no-apps
.\DisplaySwitcher.exe profile3
.\DisplaySwitcher.exe toggle
.\DisplaySwitcher.exe list
```

Use the matching number for each profile you add, such as `profile3` or `profile4`. The legacy arguments `pc`, `tv`, and `tv-no-apps` still work. `list` shows displays, sound outputs, profiles, and configured apps. The switch commands use the same settings as the window and tray menu. In a terminal they switch directly, print the result, and exit. From a shortcut or launcher app, they hand the switch to the tray app.

## Build from source

From the repository root on Windows, run the following.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

The script uses the Windows .NET Framework C# compiler and writes `DisplaySwitcher.exe` to the repository root. Exit the running copy from the tray before rebuilding. The version is set in `src/AssemblyInfo.cs`.

Settings are stored at `%APPDATA%\TVMode\settings.ini`.
