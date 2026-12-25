# Usage guide

1. Add a repository by GitHub URL or owner/name.
2. Review its asset rule in repository details, or clear the rule to select an asset manually.
3. Choose a download location and click **Update**, or update multiple repositories together.

Asset rules are case-sensitive: `*` matches any text, `?` one character, and `{x64,amd64}` either alias. Separate patterns with spaces or newlines; every inclusion must match, and `!` excludes matches. A rule must select exactly one asset. Example: `*.exe *x64* !*lt12*`. Without a rule, selections follow the saved **asset index**, even when filenames change.

Debian packages install with administrator authorization when `apt-get` is available; otherwise, `.deb` files are saved as ordinary downloads; on systems with `pacman`, `.pkg.tar.zst` and `.pacman` packages install using `pacman -U`; AppImages integrate into the Linux application menu; Windows installers launch interactively. Other files are saved to the download directory. Enable **Auto-extract** for supported archives. **Save file anyway** keeps an additional installer copy. Installed Arch packages can be uninstalled with `pacman -R` from GHD; older entries without a recorded package name ask for it first. Saved installers are kept for reinstalling.

On Linux, installing a local archive automatically extracts it into its own folder under GHD’s data directory (`apps/`) and adds an application-menu entry for its executable. Other platforms still ask for an extraction folder. A single detected executable is selected automatically; otherwise, a file picker opens in the extraction folder. The choice is reused for reinstalls. Cancelling the picker keeps the extracted app without a menu entry. Use **Choose icon…** on an installed archive app to select a PNG, SVG, or XPM image for its menu entry. GHD saves a copy of the icon and reuses it for reinstalls and new archive versions. Without a custom icon, GHD uses an archive’s `icon.png` or `icon.svg` when available. Uninstall removes the generated entry and the entire managed application folder, including files created by the app. Original archives, saved installers, and chosen icons are kept for reinstalling. Archives extracted into manually chosen folders have no uninstall action. Local archive entries do not store a list of extracted files.

On Linux, use **Launch arguments…** in repository details or on an installed local AppImage or archive to customize its application-menu command. For example, enter `--disable-gpu --profile "Work profile"`. Arguments are saved across updates and reinstalls; saving an empty value removes them. Quotes group values containing spaces, and a backslash escapes the next character outside single quotes. Arguments are literal values: shell expansion and desktop field codes such as `%f` are not interpreted. Changes apply immediately when a launcher exists; repository options also apply on the next installation.

Closing the desktop window leaves the app in the tray; use **Quit** to exit. Launch again to show it, or use `--hidden` to start in the tray.

In **Settings → Notifications**, choose alerts once per new release (per app session) or recurring reminders at a configurable interval, default **15 minutes**. Optional quiet hours apply; the desktop app must stay running.

On KDE Plasma, desktop operations (downloads, updates, reinstalls, local installs, and uninstalls) also appear as native job notifications. Downloads report progress and speed; extraction reports percentages, and installation phases show status text. KDE’s Cancel button cancels downloads where supported; an installation already in progress finishes first. Disable **Settings → Notifications → KDE progress notifications** to turn off these job notifications independently of update and completion alerts. The preference is saved and applies to new desktop operations. These job notifications also follow the desktop notification master switch and quiet hours. Routine update checks do not create job notifications.

The CLI also reports updates, reinstalls, and local installs to KDE when a session bus is available. KDE notification support is optional: other desktops, headless sessions, and notification-service failures do not prevent operations from running.

For private repositories or authenticated requests, configure a personal access token in the desktop token manager, web settings, or with `ghd pat set YOUR_TOKEN`. Tokens are stored separately from repository exports: they are kept in the system keyring, or in server mode in the file `github-token` in the server’s data directory, readable only by root. Importing configuration replaces the tracked repositories.

[Installation](installation.md) · [CLI reference](cli.md) · [Back to README](../README.md)

## Logs

In **Settings → Logs**, use **Open logs folder** to open the application logs in your file manager. **Limit saved log files** is enabled by default and keeps **30 files**, including the current log. You can choose a different positive file count. Leave the limit off to keep all logs. Changes save automatically; LoggerLib removes older files beyond the limit when the next log is created.

Downloads and installations run in the background service, whose log you can watch live in the settings (**Show live log** in the desktop app, **Show log** in the web UI) or with `ghd daemon logs --follow`. Every line of an operation carries its job ID, which is also shown when an operation fails.

## Crash reports and logs

Who receives the data, for how long, and your rights: [privacy notice](privacy.md).

At the first start, the desktop app, CLI and web UI ask what may be sent to [Crashdesk](https://github.com/Tobias2888/crashdesk): **nothing**, **crash reports only**, or **crash reports and logs**. The choice is stored per machine and can be changed in the settings (desktop and web) or with `ghd crash-reports off|crashes|logs`.

- **Crash reports** contain the error, where in the program it happened, the app version and the operating system. The error text can contain file paths and names. Reports that cannot be sent right away are kept and sent at the next start.
- **Logs** are sent two ways: line by line every 30 seconds (searchable in Crashdesk's **Logs** page), and the whole log file when the app closes (Crashdesk's **Log files** page). A file that could not be uploaded then, because the app was killed, offline or over Crashdesk's limit of 10 files an hour, is uploaded at the next start. Files over 2 MB are cut to their last 2 MB. The log file’s header, which names the computer, is sent without that name.
- **Logs contain personal data:** repository, file and folder names, package manager output, user names, this computer's network addresses, the user names and IP addresses of everyone who logs in to the web UI, and the IP addresses of failed logins. In server mode that includes other people, so tell them before you turn logs on. Logs carry a random ID of the installation. The current log is sent from its start, including what was logged before you agreed.
- The home folder of the account the app runs as is replaced with `~`; in server mode that is root’s, so the home folders of users stay readable. The app does not log passwords or your access token.

**Own Crashdesk server:** create an app in your Crashdesk with the marker `GithubDownloader`, then paste the crash report address from its settings page (`https://crashes.example.org/v1/apps/<key>/crash`) into **Crashdesk server** in the settings, or run `ghd crash-reports server <address>`. Leave it empty, or use `ghd crash-reports server default`, for the built-in server. Addresses must use `https://`; `http://` only works for the same computer.
