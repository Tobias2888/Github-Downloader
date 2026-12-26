# Usage guide

1. Add a repository by its link, or by owner and name.
2. Review its asset rule in repository details, or clear the rule to select an asset manually.
3. Choose a download location and click **Update**, or update multiple repositories together.

Asset rules are case-sensitive: `*` matches any text, `?` one character, and `{x64,amd64}` either alias. Separate patterns with spaces or newlines; every inclusion must match, and `!` excludes matches. A rule must select exactly one asset. Example: `*.exe *x64* !*lt12*`. Without a rule, selections follow the saved **asset index**, even when filenames change.

Debian packages install with administrator authorization when `apt-get` is available; otherwise, `.deb` files are saved as ordinary downloads; on systems with `pacman`, `.pkg.tar.zst` and `.pacman` packages install using `pacman -U`; AppImages integrate into the Linux application menu; Windows installers launch interactively. Other files are saved to the download directory. Enable **Auto-extract** for supported archives. **Save file anyway** keeps an additional installer copy. When several repositories are updated together, all their packages are installed with one `apt-get` or `pacman` command, so your password is needed only once. If that command fails, none of them is installed; update them one by one to find the package that causes it. Installed Arch packages can be uninstalled with `pacman -R` from GHD; older entries without a recorded package name ask for it first. Saved installers are kept for reinstalling.

On Linux, installing a local archive automatically extracts it into its own folder under GHD’s data directory (`apps/`) and adds an application-menu entry for its executable. Other platforms still ask for an extraction folder. A single detected executable is selected automatically; otherwise, a file picker opens in the extraction folder. The choice is reused for reinstalls. Cancelling the picker keeps the extracted app without a menu entry. Use **Choose icon…** on an installed archive app to select a PNG, SVG, or XPM image for its menu entry. GHD saves a copy of the icon and reuses it for reinstalls and new archive versions. Without a custom icon, GHD uses an archive’s `icon.png` or `icon.svg` when available. Uninstall removes the generated entry and the entire managed application folder, including files created by the app. Original archives, saved installers, and chosen icons are kept for reinstalling. Archives extracted into manually chosen folders have no uninstall action. Local archive entries do not store a list of extracted files.

On Linux, use **Launch arguments…** in repository details or on an installed local AppImage or archive to customize its application-menu command. For example, enter `--disable-gpu --profile "Work profile"`. Arguments are saved across updates and reinstalls; saving an empty value removes them. Quotes group values containing spaces, and a backslash escapes the next character outside single quotes. Arguments are literal values: shell expansion and desktop field codes such as `%f` are not interpreted. Changes apply immediately when a launcher exists; repository options also apply on the next installation.

Closing the desktop window leaves the app in the tray; use **Quit** to exit. Launch again to show it, or use `--hidden` to start in the tray.

In **Settings → Notifications**, choose alerts once per new release (per app session) or recurring reminders at a configurable interval, default **15 minutes**. Optional quiet hours apply; the desktop app must stay running.

On KDE Plasma, desktop operations (downloads, updates, reinstalls, local installs, and uninstalls) also appear as native job notifications. Downloads report progress and speed; extraction reports percentages, and installation phases show status text. KDE’s Cancel button cancels downloads where supported; an installation already in progress finishes first. Disable **Settings → Notifications → KDE progress notifications** to turn off these job notifications independently of update and completion alerts. The preference is saved and applies to new desktop operations. These job notifications also follow the desktop notification master switch and quiet hours. Routine update checks do not create job notifications.

The CLI also reports updates, reinstalls, and local installs to KDE when a session bus is available. KDE notification support is optional: other desktops, headless sessions, and notification-service failures do not prevent operations from running.

Importing configuration replaces the tracked repositories. Exports contain the pinned and skipped versions, but no access tokens.

[Installation](installation.md) · [CLI reference](cli.md) · [Back to README](../README.md)

## Platforms

| Platform | Public server | Your own server | Token for private projects |
|---|---|---|---|
| GitHub | github.com | not supported (GitHub Enterprise) | fine-grained with read access to **Contents**, or classic with `repo` |
| GitLab | gitlab.com | yes | `read_api` |
| Forgejo | codeberg.org | yes | `read:repository` |
| Gitea | gitea.com | yes | `read:repository` |

Paste the link of the repository, such as `https://gitlab.com/group/subgroup/project`. The app recognizes the platform from the address: it knows the public servers above and asks any other server for its version. If that fails, for example because the server hides its API, choose the platform yourself. You can also enter owner and name. They are looked up on GitHub, on the public server of the platform you choose, or on your own server if you enter its address. On GitLab, the owner can be a group with subgroups, such as `group/subgroup`.

Servers in a folder (`https://example.org/git/owner/project`) and on another port work too.

Repositories outside GitHub are shown with their server, such as `codeberg.org/owner/project`. Projects with the same path on different servers have separate entries, folders and menu entries. Repositories from older versions of the app stay on GitHub and need no change.

### Access tokens

A token gives access to private projects and raises the limit of requests. Each server has its own: enter it with the address of the server in the desktop app or the web settings, or run `ghd pat set --server https://git.example.org`. Without a server, the token is for GitHub.

A token is only sent to the server it was saved for, never to another one that a link or a redirect leads to. Servers other than your own computer must use `https://` for that.

Tokens are kept in the system keyring. In server mode they are in files readable only by root in the server’s data directory: `github-token` for GitHub and one file starting with `token-` for each other server. The list of servers is in `token-servers.json`, without the tokens.

### Differences between the platforms

- **GitLab** has no pre-releases. The app treats releases announced for a later date as such.
- **GitLab** releases contain links instead of files. The app offers links to files, on any server. Links to container images, runbooks and web pages are left out, and the details of the repository say so. The archives of the source code that GitLab adds to each release are not offered.
- **Private GitLab projects:** files in the package registry can be downloaded with the token. Files that were uploaded on the web page of the release may need a login in the browser; the app then says that it got a web page instead of the file.
- If a platform refuses a request, the message names the server and the reason, such as a missing token or too many requests.

## Skipping versions

If you do not want a version, choose **Skip** in the details of the repository, or run `ghd repo <id> skip`. It is then not announced or installed any more, also after a restart. The app offers the next suitable older release instead if it is not the installed one, and every newer release as usual. You can skip several versions and allow each one again by itself.

- Skipping does not change what is installed. If you skip the version that is installed, it stays, and no older one is offered.
- **Update all** leaves out skipped versions. To install one anyway, select it as the version of the repository and confirm the question, or use `ghd update <id> --allow-skipped`.
- The desktop app, web UI and `ghd` share the list. It is part of exports.

## Logs

In **Settings → Logs**, use **Open logs folder** to open the application logs in your file manager. **Limit saved log files** is enabled by default and keeps **30 files**, including the current log. You can choose a different positive file count. Leave the limit off to keep all logs. Changes save automatically; LoggerLib removes older files beyond the limit when the next log is created.

Downloads and installations run in the background service, whose log you can watch live in the settings (**Show live log** in the desktop app, **Show log** in the web UI) or with `ghd daemon logs --follow`. Every line of an operation carries its job ID, which is also shown when an operation fails.

## Crash reports and logs

Who receives the data, for how long, and your rights: [privacy notice](privacy.md).

At the first start, the desktop app, CLI and web UI ask what may be sent to [Crashdesk](https://github.com/Tobias2888/crashdesk): **nothing**, **crash reports only**, or **crash reports and logs**. The choice is stored per machine and can be changed in the settings (desktop and web) or with `ghd crash-reports off|crashes|logs`.

- **Crash reports** contain the error, where in the program it happened, the app version and the operating system. The error text can contain file paths and names. Reports that cannot be sent right away are kept and sent at the next start.
- **Logs** are sent two ways: line by line every 30 seconds (searchable in Crashdesk's **Logs** page), and the whole log file when the app closes (Crashdesk's **Log files** page). A file that could not be uploaded then, because the app was killed, offline or over Crashdesk's limit of 10 files an hour, is uploaded at the next start. Files over 2 MB are cut to their last 2 MB. The log file’s header, which names the computer, is sent without that name.
- **Logs contain personal data:** repository, file and folder names, package manager output, user names, this computer's network addresses, the user names and IP addresses of everyone who logs in to the web UI, and the IP addresses of failed logins. In server mode that includes other people, so tell them before you turn logs on. Logs carry a random ID of the installation. The current log is sent from its start, including what was logged before you agreed.
- The home folder of the account the app runs as is replaced with `~`; in server mode that is root’s, so the home folders of users stay readable. The app does not log passwords or your access tokens.

**Own Crashdesk server:** create an app in your Crashdesk with the marker `GithubDownloader`, then paste the crash report address from its settings page (`https://crashes.example.org/v1/apps/<key>/crash`) into **Crashdesk server** in the settings, or run `ghd crash-reports server <address>`. Leave it empty, or use `ghd crash-reports server default`, for the built-in server. Addresses must use `https://`; `http://` only works for the same computer.
