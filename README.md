# Nexus

A read-only FFXIV companion for your tablet, in the browser, on your own home network.

| | What you get | Where it runs |
|---|---|---|
| **Nexus plugin** | Live map with your party, quests and FATEs; teleport list with costs; activity progress; friends and Free Company | Inside the game, through Dalamud |
| **Nexus Suite** (optional) | Everything above, plus app buttons, volume control, app switching and PC monitoring | A small Windows app in the tray |

This is an early version for testers. Expect rough edges, and please [report them](https://github.com/jasperlavender/FFXIV-Nexus/issues).

## Install the plugin

You need Windows, FFXIV started through [XIVLauncher](https://goatcorp.github.io), and a tablet or phone with a current browser on the same network. No root or special firmware is needed.

1. In the game, type `/xlsettings`, open **Experimental**, and paste this under **Custom Plugin Repositories**. Press **+** and save.
   ```
   https://github.com/jasperlavender/FFXIV-Nexus/releases/latest/download/repo.json
   ```
2. Type `/xlplugins`, search for **Nexus** and install it.
3. Type `/nexus`. The window walks you through the firewall step, the certificate, the address and the pairing code.

Updates appear in `/xlplugins` like for any other plugin. The deck, sound, apps and monitor tabs stay grey until you add Nexus Suite.

**About the certificate:** your PC makes its own, so the tablet's connection is encrypted. On Android, copy the file to the tablet and install it under Settings > **CA certificate**. On an iPad, install the profile and then turn it on under General > About > Certificate Trust Settings. It is only valid for home-network addresses, not for websites.

## Add Nexus Suite

Download `Nexus-Suite` from the [latest release](https://github.com/jasperlavender/FFXIV-Nexus/releases/latest), extract it, and follow `START HERE.html`. It isn't signed, so Windows may warn before it runs. `SHA256SUMS.txt` in the release lets you check the download.

While Nexus Suite runs, it serves the tablet and the plugin only feeds it. Close it, and the plugin takes over again within a few seconds. Both share one pairing, so you never pair twice.

## Privacy and safety

- **Read-only.** Nexus reads what the game client already knows. It sends no commands, input or packets to the game, asks its servers for nothing extra, and automates nothing.
- **Home network only.** It never connects your tablet over the internet, and never picks a VPN by itself. The firewall rule covers one program, one port, and devices on your own network.
- **Paired devices only.** Pairing uses a code that works once, for 3 minutes. You can remove a device at any time.
- **No account, no telemetry.** Nexus Suite looks on GitHub once a day for a new version, which you can turn off. Dalamud checks for plugin updates itself.
- **Your choice.** Third-party tools aren't permitted by the FFXIV terms of service. Reading only lowers the risk, but doesn't remove it.

After a big game patch, the plugin may stop until it gets an update.

## Build it yourself

You need the .NET 10 SDK and Dalamud's files, which XIVLauncher already put on your PC.

```
powershell -ExecutionPolicy Bypass -File setup/build.ps1     # everything, into dist/release
dotnet run --project tests/Nexus.Tests -c Release            # unit tests
```

[docs/DEVELOPING.md](docs/DEVELOPING.md) explains how the parts fit together, how to test, and how to publish a version.

## License

[MIT](LICENSE), with parts by others listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Nexus is unofficial and not affiliated with Square Enix. FINAL FANTASY XIV © SQUARE ENIX. No game files are included; maps and icons are read from your own installation.
