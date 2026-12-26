# CLI reference

Use `ghd --help` for all commands.

A repository is named by its ID, such as `r1f3a9c2e`, or by its position in the list, starting at 0. `ghd list repos` shows both. The ID never changes, while the position does when repositories are sorted or removed, so use the ID in scripts. Assets are named by their position in `ghd list assets`.

```bash
ghd add https://github.com/owner/repository
ghd add https://gitlab.com/group/subgroup/project
ghd add https://git.example.org/owner/project --provider forgejo   # if it is not recognized
ghd add group/subgroup project --provider gitlab                  # on gitlab.com
ghd add owner project --server git.example.org                    # on your own server
ghd list repos
ghd list assets 0
ghd repo 0 set-asset 1
ghd repo 0 set-asset-rule "*linux*x64*.AppImage"
ghd repo 0 skip                   # do not offer this version; "unskip v2.0" allows it again
ghd check
ghd update --all
ghd update 0 --dry-run            # only show what would be done
ghd pat set --server https://git.example.org
ghd pat list
ghd reinstall 0
ghd install-local "/path/to/package.deb"
ghd history
ghd --gui
ghd crash-reports crashes
```

[Platforms and access tokens](usage.md#platforms) · [Skipping versions](usage.md#skipping-versions)

## Scripts

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | The action failed or was cancelled |
| 2 | Invalid arguments |
| 3 | There is no such repository |
| 4 | A platform (such as GitHub) could not be reached or refused the request |

With several repositories, 1 means that at least one download or installation failed. 4 means that at least one repository could not be checked but nothing else failed; the others were still updated. If a repository cannot be checked, `ghd update` can still install the last known release. Excluded repositories and skipped versions are no failure with `--all`. `ghd update <id>` fails with 1 if the offered version is skipped, unless you add `--allow-skipped`.

### JSON

`--json` works with `list`, `repo`, `add`, `remove`, `check`, `update`, `reinstall` and `install-local`. Standard output then contains exactly one JSON object, also if the command fails. Progress and messages go to standard error. Access tokens are never part of it. (`ghd history --json` has its own format: a list of entries.)

Every object has:

| Field | Content |
|---|---|
| `exitCode` | the exit code of the command |
| `error` | why it failed, or `null` |

The other fields depend on the command and are missing if it failed too early:

| Command | Fields |
|---|---|
| `list repos` | `repositories`: list of repositories |
| `list assets` | `id`; `assets`: list of `index`, `name`, `selected` |
| `list versions` | `id`; `versions`: list of `version`, `selected`, `installed`, `skipped`, newest first |
| `repo` | `repository`: the repository after the change |
| `add`, `remove` | `action`, `repository` |
| `check` | `action`; `repositories`: list of results |
| `update`, `reinstall` | `action`, `dryRun`; `repositories`: list of results, or of plans with `--dry-run` |
| `install-local` | `action`, `file` |

**Repository:** `id`, `position`, `name`, `provider` (`github`, `gitlab`, `gitea`, `forgejo`), `webUrl`, `description`, `installedVersion`, `offeredVersion`, `updateAvailable`, `offeredVersionSkipped`, `releaseDate`, `selectedVersion` (`latest` or a version), `channel` (`stable`, `prerelease`), `skippedVersions`, `excludedFromUpdateAll`, `downloadPath`, `assetRule`, `selectedAsset`, `assetStatus`. Unknown versions are empty texts.

**Result:** `id`, `name`, `status`, `message`, `checkError`, `installedVersion`, `offeredVersion`, `updateAvailable`. The versions are those after the command. `status` is `succeeded`, `failed`, `partialFailure`, `skipped` (nothing was to be done, `message` says why) or `interrupted`. `checkError` says why the newest release is not known, or is `null`.

**Plan:** `id`, `name`, `status`, `installedVersion`, `offeredVersion`, `fileName`, `action`, `message`, `checkError`.

- `status`: `update`, `reinstall`, `upToDate`, `excluded`, `skippedVersion`, `noRelease` or `noFile` (no file is selected)
- `action`: `extract`, `installDeb`, `installArch`, `installAppImage`, `runInstaller` or `save`; `null` if nothing would be done

Later versions can add fields, but keep these.

### Dry runs

`ghd update` and `ghd reinstall` with `--dry-run` show which version and file would be used and what would be done. They download and install nothing and do not change the repositories. The exit code is the one the command would probably have.

To know the current releases, a dry run asks the platform. These requests only read, but count towards its limit of requests:

| Platform | Request |
|---|---|
| GitHub | `GET /repos/{owner}/{repo}/releases`; for a selected version also `…/releases/tags/{tag}` |
| GitLab | `GET /projects/{path}/releases`; also `…/releases/{tag}` |
| Gitea, Forgejo | `GET /repos/{owner}/{repo}/releases`; also `…/releases/tags/{tag}` |

As with every command, the background service is started if it does not run, and the log is written.

### Examples

These use [jq](https://jqlang.org).

```bash
# The ID of a repository, for later commands
id=$(ghd list repos --json | jq -r '.repositories[] | select(.name == "owner/app") | .id')

# Repositories with an update
ghd check --json 2>/dev/null | jq -r '.repositories[] | select(.updateAvailable) | "\(.name) \(.offeredVersion)"'

# Update everything and report what failed
result=$(ghd update --all --json 2>/dev/null)
case $? in
  0) echo "Everything is up to date." ;;
  4) echo "Not every repository could be checked:"
     echo "$result" | jq -r '.repositories[] | select(.checkError) | "\(.name): \(.checkError)"' ;;
  *) echo "$result" | jq -r '.error, (.repositories[]? | select(.status == "failed") | "\(.name): \(.message)")' ;;
esac

# Ask before an update
ghd update "$id" --dry-run && read -rp "Continue? [y/N] " answer && [ "$answer" = y ] && ghd update "$id"
```

## Background service

The desktop app, `ghd` and the web UI all work through one background service, so they can be used at the same time and show the same state. `ghd` starts it when needed. The web UI and server mode are only available with the [Linux packages](installation.md#linux-packages).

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
