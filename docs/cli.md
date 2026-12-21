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

The first interactive run asks what may be sent to Crashdesk: nothing, crash reports only, or crash reports and logs. Change the answer at any time with `ghd crash-reports off`, `ghd crash-reports crashes` or `ghd crash-reports logs`; `ghd crash-reports` shows the current choice. When input or output is redirected, nothing is asked and nothing is sent until you choose.

To use your own [Crashdesk](https://github.com/Tobias2888/crashdesk) server, create an app there with the marker `GithubDownloader` and pass the crash report address from its settings page: `ghd crash-reports server https://crashes.example.org/v1/apps/<key>/crash`. `ghd crash-reports server default` goes back to the built-in server.

[Installation](installation.md) · [Usage guide](usage.md) · [Back to README](../README.md)
