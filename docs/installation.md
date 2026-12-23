# Installation

Choose your OS and architecture from [Releases](https://github.com/Tobias2888/Github-Downloader/releases). Builds include the .NET runtime.

- **Windows:** run the installer.
- **macOS:** extract the archive and launch `Github-Downloader`.
- **AppImage:** make it executable and launch it. Install `libnotify-bin` for desktop notifications on Debian/Ubuntu.
- **Linux packages:** there are two, for `x64`/`x86_64` and `arm64`/`aarch64`. Only one can be installed at a time.

| Package | Contains |
| --- | --- |
| `github-downloader` | Desktop app, `ghd`, web UI |
| `github-downloader-headless` | `ghd` and web UI, for servers |

```bash
# Debian/Ubuntu
sudo apt install ./github-downloader_<version>_<arch>.deb
sudo apt install ./github-downloader-headless_<version>_<arch>.deb

# Arch Linux
sudo pacman -U ./github-downloader-<version>-1-<arch>.pkg.tar.zst
sudo pacman -U ./github-downloader-headless-<version>-1-<arch>.pkg.tar.zst
```

Launch the desktop app from your application menu, or run `ghd`. Both use one [background service](cli.md#background-service), which starts at login or when it is needed. The web UI is only available with these packages.

## Switching from the older packages

Version 3.9 replaces `github-downloader-cli` and `github-downloader-web`. Install one of the two new packages **once by hand, in a terminal**, as shown above; it removes the old ones. Your repositories and settings are kept. If the web service already ran as root (3.8.3), turn on server mode: it uses the same data.

- Do not switch from the old web UI: removing `github-downloader-web` stops the installation that is running in it.
- On Arch, do not switch from within the app if `github-downloader-cli` is installed: `pacman` has to ask whether it may remove that package.
- If GitHub Downloader updates itself from its own repository entry, change the asset or asset rule there if it names one of the old packages.
- The web UI is now **off** until you turn it on: `ghd daemon web on`, or server mode for a server.

Switching between the two new packages works the same way and keeps the mode.

## Web UI

```bash
ghd daemon web on      # http://localhost:2008, only from this computer
```

You log in with your own Linux account and password. The desktop app has the same switch in **Settings → Web access**, where you can also change the port and allow other computers. The password check uses the PAM service `/etc/pam.d/github-downloader`, which the packages install; accounts that need a second factor at login cannot log in. After five wrong passwords from one address, logins from it are blocked for 15 minutes.

A user's service ends when they log out. On a computer without a screen, keep it running with `sudo loginctl enable-linger <user>`, or use server mode.

## Server mode

One service for the whole computer. It runs as root and starts at boot, so nobody has to log in:

```bash
sudo ghd daemon mode server   # also turns the web UI on, for the network, and prints its address
sudo ghd daemon mode user     # back to one service per user
```

- Members of the `sudo`, `wheel` or `admin` group can log in to the web UI. For other groups, run `sudo systemctl edit github-downloader-server.service` and add:

  ```ini
  [Service]
  Environment=Authentication__AllowedGroups=ghd-admins
  ```

- **The web UI uses plain HTTP**, so passwords and the login cookie are sent unencrypted. Use a reverse proxy with HTTPS for access from other computers. To make the web UI reachable only for a proxy on the same computer: `sudo ghd daemon access local`.
- The server has its own repository list, kept in root's home. To take over yours, export it before you switch and import it in the server's web UI.
- Without the web UI, use `sudo ghd`. The desktop app cannot be used in server mode.
- See what it does with `sudo ghd daemon logs --follow` or `sudo journalctl -u github-downloader-server.service`.

## Building from source

Install the .NET 10 SDK and clone with submodules:

```sh
git clone --recurse-submodules https://github.com/Tobias2888/Github-Downloader.git
cd Github-Downloader
dotnet build Github-Downloader.slnx
dotnet test GithubDownloader.Tests/GithubDownloader.Tests.csproj
```

For an existing checkout, run `git submodule update --init --recursive` before building. The projects under `libs/` build FileLib, LoggerLib, SecretsLib, and KdeNotificationDBusLib from their pinned repositories. Access to private submodules requires GitHub authentication. After pulling changes to submodule versions, run the update command again.

The application version is defined in `Directory.Build.props`. Run `bash build-releases.sh` from `builds/` to prepare a release; it prompts for the new version, updates it in `Directory.Build.props` and the Windows installers, and writes all packages to `release-assets/`. The templates of the Linux packages are in `builds/linux/`.

[Usage guide](usage.md) · [CLI reference](cli.md) · [Back to README](../README.md)
