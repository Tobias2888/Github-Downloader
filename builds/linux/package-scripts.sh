# Used by the Debian and Arch package scripts; build-releases.sh puts it at their start.
# None of this restarts a running daemon on an update: it may be the one installing it, and it restarts itself
# as soon as no job is running.

# Units of users and of the system are separate in systemd, so both can have the same name.
user_unit=ghdd.service
server_unit=ghdd.service
server_link=/etc/systemd/system/multi-user.target.wants/$server_unit
# Carries the mode from a removed package to the one that replaces it. /run is emptied at every boot.
mode_file=/run/github-downloader.mode

before_install() {
    # The first version with the units, or a new installation; an update keeps what is set up.
    if [ ! -e "$mode_file" ] && [ ! -e "/usr/lib/systemd/user/$user_unit" ]; then
        echo user > "$mode_file"
    fi
}

after_install() {
    command -v systemctl >/dev/null 2>&1 || return 0
    if [ -d /run/systemd/system ]; then systemctl daemon-reload || true; fi
    [ -e "$mode_file" ] || return 0
    case "$(cat "$mode_file")" in
        user) systemctl --quiet --global enable "$user_unit" || true ;;
        server)
            systemctl --quiet enable "$server_unit" || true
            # Not waited for: the previous daemon may still be finishing the job that runs this script.
            if [ -d /run/systemd/system ]; then systemctl --no-block start "$server_unit" || true; fi
            ;;
    esac
    rm -f "$mode_file"
}

before_remove() {
    command -v systemctl >/dev/null 2>&1 || return 0
    if [ -L "$server_link" ]; then echo server
    elif systemctl --quiet --global is-enabled "$user_unit" 2>/dev/null; then echo user
    else echo off
    fi > "$mode_file"
    systemctl --quiet disable "$server_unit" || true
    systemctl --quiet --global disable "$user_unit" || true
    [ -d /run/systemd/system ] || return 0
    # Waits only briefly: a daemon that runs this script stops after it.
    timeout 10 systemctl stop "$server_unit" || true
    for folder in /run/user/*/github-downloader; do
        [ -d "$folder" ] || continue
        user=${folder#/run/user/}
        timeout 10 systemctl --user --machine="${user%%/*}@.host" stop "$user_unit" 2>/dev/null || true
    done
}
