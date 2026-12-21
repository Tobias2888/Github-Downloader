# Installation

Choose your OS and architecture from [Releases](https://github.com/Tobias2888/Github-Downloader/releases). Builds include the .NET runtime.

- **Windows:** run the installer.
- **macOS:** extract the archive and launch `Github-Downloader`.
- **AppImage:** make it executable and launch it. Install `libnotify-bin` for desktop notifications on Debian/Ubuntu.
- **Debian/Ubuntu:** install the package for your preferred interface:

```bash
sudo apt install ./github-downloader_*.deb       # Desktop
sudo apt install ./github-downloader-cli_*.deb   # CLI
sudo apt install ./github-downloader-web_*.deb   # Web
```

- **Arch Linux:** download the `.pkg.tar.zst` package for your preferred interface and architecture (`x86_64` or `aarch64`), then install it with `pacman`:

```bash
sudo pacman -U ./github-downloader-<version>-<arch>.pkg.tar.zst       # Desktop
sudo pacman -U ./github-downloader-cli-<version>-<arch>.pkg.tar.zst   # CLI
```

Replace `<version>` and `<arch>` with the values in the downloaded filename. Launch the desktop app from your application menu, or run `ghd` for the CLI. Arch packages are available for the desktop app and CLI.

The Debian/Ubuntu web package installs a system service that runs as root and starts at boot, so no one has to log in on the server. Installing the package enables and starts it; open [localhost:2008](http://localhost:2008). Manage it with:

```bash
sudo systemctl status github-downloader-web.service
sudo systemctl restart github-downloader-web.service
```

Versions up to 3.8.2 ran it as a user service. After upgrading, stop the old instance once (`systemctl --user disable --now github-downloader-web.service` as the user who ran it), or log out, so the system service can use port 2008. The system service keeps its settings in root's home, so add your repositories again.

The web UI asks you to log in with a Linux account on the server. Only members of the `sudo`, `wheel` or `admin` group may use it. To allow other groups, add an override with `sudo systemctl edit github-downloader-web.service`:

```ini
[Service]
Environment=Authentication__AllowedGroups=ghd-admins
```

After five wrong passwords from one address, logins from it are blocked for 15 minutes. The password check uses the PAM service `/etc/pam.d/github-downloader-web`, which the package installs. Accounts that need a second factor at login cannot log in.

The web service downloads and installs on the **server**, and it runs as root and listens on all network interfaces. The login cookie and password are sent unencrypted over plain HTTP, so use an HTTPS reverse proxy for access from other machines.

## Building from source

Install the .NET 10 SDK and clone with submodules:

```sh
git clone --recurse-submodules https://github.com/Tobias2888/Github-Downloader.git
cd Github-Downloader
dotnet build Github-Downloader.slnx
dotnet test GithubDownloader.Tests/GithubDownloader.Tests.csproj
```

For an existing checkout, run `git submodule update --init --recursive` before building. The projects under `libs/` build FileLib, LoggerLib, SecretsLib, and KdeNotificationDBusLib from their pinned repositories. Access to private submodules requires GitHub authentication. After pulling changes to submodule versions, run the update command again.

The application version is defined in `Directory.Build.props`. Run `bash build-releases.sh` from `builds/` to prepare a release; it prompts for the new version and updates the shared version and package metadata before publishing.

[Usage guide](usage.md) · [CLI reference](cli.md) · [Back to README](../README.md)
