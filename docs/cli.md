# CLI reference

Repository and asset IDs are zero-based list positions. Use `ghd --help` for all commands.

```bash
ghd add https://github.com/owner/repository
ghd list repos
ghd list assets 0
ghd repo 0 set-asset 1
ghd repo 0 set-asset-rule "*linux*x64*.AppImage"
ghd check
ghd update --all
ghd reinstall 0
ghd install-local "/path/to/package.deb"
ghd history
ghd --gui
ghd crash-reports crashes
```

The exit code is 0 if the command succeeded, 1 if it failed and 2 if it was used wrongly. `ghd check` and `ghd update` also return 1 if any repository could not be checked, even if others were updated.

## Background service

The desktop app, `ghd` and the web UI all work through one background service, so they can be used at the same time and show the same state. `ghd` starts it when needed.

```bash
ghd daemon status                 # version, mode, web address, running operations
ghd daemon web on                 # turn the web UI on (off by default)
ghd daemon port 2008              # change its port
ghd daemon access local           # this computer only; "network" allows other computers
sudo ghd daemon mode server       # one service for the whole computer, for servers
ghd daemon logs --follow          # show the log live
ghd daemon logs --job 3f2a9c01    # everything one operation did
```

Updates and installs are queued one after another. Ctrl+C cancels the operation of the command; a package that is already being installed is finished first. If sudo needs your password, `ghd` asks for it before the operation starts.

Outside server mode, `sudo` is not needed: `sudo ghd` works like `ghd`, as you and with your repositories.

In server mode the service runs as root, so use `sudo ghd` or the web UI. The web UI uses plain HTTP: put it behind a reverse proxy with HTTPS if others can read your network traffic.

## Crash reports

The first interactive run asks what may be sent to Crashdesk: nothing, crash reports only, or crash reports and logs. Change the answer at any time with `ghd crash-reports off`, `ghd crash-reports crashes` or `ghd crash-reports logs`; `ghd crash-reports` shows the current choice. When input or output is redirected, nothing is asked and nothing is sent until you choose.

To use your own [Crashdesk](https://github.com/Tobias2888/crashdesk) server, create an app there with the marker `GithubDownloader` and pass the crash report address from its settings page: `ghd crash-reports server https://crashes.example.org/v1/apps/<key>/crash`. `ghd crash-reports server default` goes back to the built-in server.

[Installation](installation.md) · [Usage guide](usage.md) · [Back to README](../README.md)
