#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

show_title() {
    if [[ -t 1 && "${TERM:-dumb}" != "dumb" && ! -v NO_COLOR ]]; then
        printf '\n\033[36m──\033[0m \033[1m%s\033[0m \033[36m──\033[0m\n' "$1"
    else
        printf '\n── %s ──\n' "$1"
    fi
}

APPIMAGE_PACKAGE_DIR="./github-downloader-linux-x64-appimage"
OSX_X64_PUBLISH_DIR="./github-downloader-osx-x64"
OSX_ARM64_PUBLISH_DIR="./github-downloader-osx-arm64"
WIN_X64_PUBLISH_DIR="./win-x64"
WIN_ARM64_PUBLISH_DIR="./win-arm64"
WINDOWS_INSTALLER="./windows-installer.nsi"
# Templates of the Linux packages; @NAME@ is replaced while building.
TEMPLATES="./linux"

show_title "Preparing release version"
VERSION_PROPS="../Directory.Build.props"
for file in "$VERSION_PROPS" "$WINDOWS_INSTALLER" "$TEMPLATES/package-scripts.sh"; do
    if [ ! -f "$file" ]; then
        echo "Not found: $file"
        exit 1
    fi
done
VERSION=$(sed -n 's/^[[:space:]]*<Version>\([^<]*\)<\/Version>[[:space:]]*$/\1/p' "$VERSION_PROPS")
if [ -z "$VERSION" ]; then
    echo "Could not read Version from $VERSION_PROPS"
    exit 1
fi
echo "Current version: $VERSION"

read -r -p "Enter new version number: " NEW_VERSION
if [[ ! "$NEW_VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "Enter a version in major.minor.patch format (for example, 3.5.2)."
    exit 1
fi

show_title "Updating application version to $NEW_VERSION"
sed -i "s|<Version>[^<]*</Version>|<Version>$NEW_VERSION</Version>|" "$VERSION_PROPS"

BUILD_ROOT=$(mktemp -d)
trap 'rm -rf "$BUILD_ROOT"' EXIT
BUILD_DATE=$(date +%s)

# publish <project> <runtime> <destination> <single file: true|false>
publish() {
    local project="$1" runtime="$2" destination="$3" single_file="$4"
    local project_file="../$project/$project.csproj"
    show_title "Publishing $project ($runtime)"
    # Compiled ahead of time, the programs start faster and need less memory for compiling while they run.
    dotnet restore "$project_file" -r "$runtime" /p:PublishReadyToRun=true
    dotnet publish "$project_file" \
        --no-restore \
        -c Release \
        -r "$runtime" \
        --self-contained true \
        --output "$destination" \
        /p:PublishReadyToRun=true \
        "/p:PublishSingleFile=$single_file"
}

# Adds a program to a folder that other programs are already in. They share the .NET runtime and the libraries,
# which only works if the files they have in common are the same.
add_program() {
    local source="$1" destination="$2" file
    mkdir -p "$destination"
    while IFS= read -r -d '' file; do
        if [ -e "$destination/$file" ] && ! cmp -s "$source/$file" "$destination/$file"; then
            echo "The programs need different versions of $file, so they cannot share one folder."
            return 1
        fi
    done < <(cd "$source" && find . -type f -print0)
    cp -a "$source/." "$destination/"
}

# Removes the previous build from an output folder.
clear_output() {
    find "$1" -mindepth 1 ! -name .gitkeep -delete
}

fill_template() {
    sed "s/@VERSION@/$NEW_VERSION/g; s/@ARCH@/$3/g; s/@SIZE@/$4/g; s/@DATE@/$BUILD_DATE/g" "$1" > "$2"
}

build_debian_package() {
    local kind="$1" root="$2" package_arch="$3" script size
    show_title "Building Debian package: $kind ($package_arch)"
    cp -a "$TEMPLATES/debian/etc" "$root/"
    mkdir "$root/DEBIAN"
    size=$(du -sk --exclude=DEBIAN "$root" | cut -f1)
    fill_template "$TEMPLATES/debian/control.$kind" "$root/DEBIAN/control" "$package_arch" "$size"
    cp "$TEMPLATES/debian/conffiles" "$root/DEBIAN/"
    for script in preinst postinst prerm; do
        { printf '#!/bin/sh\nset -e\n'; cat "$TEMPLATES/package-scripts.sh" "$TEMPLATES/debian/$script"; } > "$root/DEBIAN/$script"
        chmod 755 "$root/DEBIAN/$script"
    done
    dpkg-deb --root-owner-group --build "$root" ./release-assets
}

build_arch_package() {
    local kind="$1" root="$2" package_arch="$3" name size
    show_title "Building Arch package: $kind ($package_arch)"
    cp -a "$TEMPLATES/arch/etc" "$root/"
    size=$(du -sb "$root" | cut -f1)
    fill_template "$TEMPLATES/arch/PKGINFO.$kind" "$root/.PKGINFO" "$package_arch" "$size"
    cat "$TEMPLATES/package-scripts.sh" "$TEMPLATES/arch/INSTALL" > "$root/.INSTALL"
    name=$(sed -n 's/^pkgname = //p' "$root/.PKGINFO")
    tar --format=gnu \
        --numeric-owner \
        --owner=0 --group=0 \
        -I 'zstd -19 -T0' \
        -cf "./release-assets/$name-$NEW_VERSION-1-$package_arch.pkg.tar.zst" \
        -C "$root" \
        .PKGINFO .INSTALL etc opt usr
}

# build_linux_packages <runtime> <Debian architecture> <Arch architecture>
build_linux_packages() {
    local runtime="$1" kind program root
    local programs="$BUILD_ROOT/$runtime"
    for program in Desktop Cli Daemon; do
        publish "GithubDownloader.$program" "$runtime" "$programs/$program" false
    done
    for kind in desktop headless; do
        for format in debian arch; do
            root="$BUILD_ROOT/$runtime-$kind-$format"
            mkdir -p "$root/usr/bin"
            cp -a "$TEMPLATES/common/." "$root/"
            add_program "$programs/Cli" "$root/opt/Github-Downloader"
            add_program "$programs/Daemon" "$root/opt/Github-Downloader"
            if [ "$kind" = desktop ]; then
                cp -a "$TEMPLATES/desktop/." "$root/"
                add_program "$programs/Desktop" "$root/opt/Github-Downloader"
            fi
            ln -s /opt/Github-Downloader/ghd "$root/usr/bin/ghd"
            chmod -R u=rwX,go=rX "$root"
            if [ "$format" = debian ]; then build_debian_package "$kind" "$root" "$2"
            else build_arch_package "$kind" "$root" "$3"
            fi
        done
    done
}

# For systems without our packages: every program is one file, and the daemon has a folder of its own.
# publish_full_and_headless <runtime> <folder of the version with the desktop app> <folder of the one without>
publish_full_and_headless() {
    publish GithubDownloader.Cli "$1" "$3" true
    publish GithubDownloader.Daemon "$1" "$3/daemon" true
    clear_output "$2"
    publish GithubDownloader.Desktop "$1" "$2" true
    add_program "$3" "$2"
}

# build_windows_installer <folder with the programs> <file name> [option for makensis]
build_windows_installer() {
    show_title "Building Windows installer: $2"
    makensis "-DVERSION=$NEW_VERSION" "-DSOURCE=$1" "-DOUTPUT=release-assets/$2" ${3:+"$3"} "$WINDOWS_INSTALLER"
}

# build_macos_archive <folder with the programs> <file name>
build_macos_archive() {
    local archive="$PWD/release-assets/$2"
    show_title "Creating macOS archive: $2"
    (cd "$(dirname "$1")" && zip -r "$archive" "$(basename "$1")")
}

show_title "Clearing previous release assets"
rm -rf release-assets/*

build_linux_packages linux-x64 amd64 x86_64
build_linux_packages linux-arm64 arm64 aarch64
clear_output "$APPIMAGE_PACKAGE_DIR/usr/bin"
publish GithubDownloader.Desktop linux-x64 "$APPIMAGE_PACKAGE_DIR/usr/bin" true
publish GithubDownloader.Daemon linux-x64 "$APPIMAGE_PACKAGE_DIR/usr/bin/daemon" true
publish_full_and_headless osx-x64 "$OSX_X64_PUBLISH_DIR" "$BUILD_ROOT/github-downloader-headless-macos-x64"
publish_full_and_headless osx-arm64 "$OSX_ARM64_PUBLISH_DIR" "$BUILD_ROOT/github-downloader-headless-macos-arm64"
publish_full_and_headless win-x64 "$WIN_X64_PUBLISH_DIR" "$BUILD_ROOT/headless-win-x64"
publish_full_and_headless win-arm64 "$WIN_ARM64_PUBLISH_DIR" "$BUILD_ROOT/headless-win-arm64"

show_title "Building AppImage (linux-x64)"
ARCH=x86_64 ./AppImage-appimagetool.AppImage "$APPIMAGE_PACKAGE_DIR"
mv ./Github_Downloader-x86_64.AppImage release-assets/Github_Downloader-x86_64.AppImage

# GitHub sorts these names, ignoring case, and installed versions without an asset rule remember a file by its position
# in that order. The names of the headless versions keep the positions of the other files, so an update finds the right
# one. WindowsSelfUpdate.cs also knows the names of the Windows installers.
for arch in x64 arm64; do
    build_windows_installer "./win-$arch" "Github-Downloader-Setup-$arch-$NEW_VERSION.exe"
    build_windows_installer "$BUILD_ROOT/headless-win-$arch" "Github-Downloader-Windows-Headless-$arch-$NEW_VERSION.exe" -DHEADLESS
    build_macos_archive "./github-downloader-osx-$arch" "github-downloader-osx-$arch.zip"
    build_macos_archive "$BUILD_ROOT/github-downloader-headless-macos-$arch" "Github_Downloader_Headless-macos-$arch.zip"
done

printf "\nBuild Finished. Press Enter to exit"
read -r _ || true
