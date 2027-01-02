# How Nexus fits together

| Folder | What it is |
|---|---|
| `src/Nexus.Protocol` | The messages the plugin sends |
| `src/Nexus.Shared` | Everything behind the tablet page, used by both halves: game data, activities, pairing, certificates, the page itself, and `SmallServer` |
| `src/Nexus.Plugin` | The Dalamud plugin: reads the game, and serves the tablet with `SmallServer` while Nexus Suite isn't running |
| `src/Nexus.Host` | Nexus Suite: tray app, settings page, and the PC controls (`IPcControls`) |
| `src/Nexus.Simulator` | Plays a made-up game for tests. Its data is always marked as simulated |
| `tests/Nexus.PluginStage` | The plugin's server outside the game, for tests |

**Taking turns.** Nexus Suite opens the local pipe `nexus-game-v1`. The plugin looks for that pipe a few times a second. If it is there, the plugin frees the port and sends its data through the pipe, in one direction only. If it is gone, the plugin serves the tablet itself. Whoever starts serving reads the shared settings in `%LOCALAPPDATA%\Nexus` again first.

**Rules for changes**

- The plugin never writes to the game, never calls the client's `Request…` functions, and checks every game pointer before use. A mistake there closes the player's game.
- Game reads happen on the game's update thread, at a low fixed rate, and only while someone is looking. Everything else happens elsewhere.
- A new optional message doesn't need a new `GameLink.Version`. Raise it only when an older half would misread something, because the two halves update at different times.
- Quest texts come from the plugin, one step at a time, and `QuestFacts.Entry` decides which journal entry belongs to a step. Never send or read a later one. The quest routes answer only for quests the character has accepted or can start.
- Pictures are read from the player's own game files when a screen shows them. Never put game files in the repository or a download. `GameData.Keep` limits how many stay on disk. Raise the number in `quest1` when `QuestFacts` changes.
- Unknown settings must survive a save, because the other half may be newer.

- The tablet port answers unencrypted requests only through `SetupPage`: the steps for a new device and the public half of the certificate. Never add anything private there.
- `Updater` installs only the version found by the check, from this repository's releases, after comparing `SHA256SUMS.txt`, and only when the user presses the button. Keep the names of the release files as they are, or older versions can't update.

## Tests

- `dotnet run --project tests/Nexus.Tests -c Release`: unit tests. Those that need the game's files skip themselves without it.
- `tests/ui/*.py`: the tablet page in a hidden Edge window. Needs Python with `websocket-client`, a Release build of `Nexus.Host`, `Nexus.Simulator` and `tests/Nexus.PluginStage`, and the `DOTNET_ROOT` variable. Set `NEXUS_STAGE=plugin` to run a test against the plugin's own server. `test_handover.py` covers both halves together.
- `tests/ui/test_reconnect.py` puts a relay between the page and Nexus that loses connections silently, as a sleeping tablet does. iPads can also get stuck in a way only a new page cures ([WebKit bug 308073](https://bugs.webkit.org/show_bug.cgi?id=308073)).
- `tests/setup/test_setup.ps1`: installing, updating, going back and removing, inside a temporary folder.

GitHub can only run the unit tests, so run the others before publishing.

## Publishing a version

1. Raise the version in `src/Directory.Build.props` and `src/Nexus.Plugin/Nexus.Plugin.csproj`, and describe it in `CHANGELOG.md`.
2. Push to `main` and wait for the **Build** check.
3. Push a tag with the same number, such as `v0.2.1`. The **Release** workflow builds again, publishes both downloads, and updates the list Dalamud reads.

Everyone with the plugin is offered the new version soon after, so try it in the game first.
