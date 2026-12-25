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
NSI_FILE_X64="./win-x64.nsi"
NSI_FILE_ARM64="./win-arm64.nsi"
# Templates of the Linux packages; @NAME@ is replaced while building.
TEMPLATES="./linux"

show_title "Preparing release version"
VERSION_PROPS="../Directory.Build.props"
for file in "$VERSION_PROPS" "$NSI_FILE_X64" "$NSI_FILE_ARM64" "$TEMPLATES/package-scripts.sh"; do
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

show_title "Updating application and installer versions to $NEW_VERSION"
sed -i "s|<Version>[^<]*</Version>|<Version>$NEW_VERSION</Version>|" "$VERSION_PROPS"
sed -i "s/^\(!define VERSION\s\+\)\"[^\"]\+\"/\1\"$NEW_VERSION\"/" "$NSI_FILE_X64" "$NSI_FILE_ARM64"

BUILD_ROOT=$(mktemp -d)
trap 'rm -rf "$BUILD_ROOT"' EXIT
BUILD_DATE=$(date +%s)

# publish <project> <runtime> <destination> <single file: true|false>
publish() {
    local project="$1" runtime="$2" destination="$3" single_file="$4"
    local project_file="../$project/$project.csproj"
    show_title "Publishing $project ($runtime)"
    dotnet restore "$project_file" -r "$runtime"
    dotnet publish "$project_file" \
        --no-restore \
        -c Release \
        -r "$runtime" \
        --self-contained true \
        --output "$destination" \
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

# The desktop app with the daemon in a folder of its own, for systems without our packages.
publish_desktop() {
    clear_output "$2"
    publish GithubDownloader.Desktop "$1" "$2" true
    publish GithubDownloader.Daemon "$1" "$2/daemon" true
}

show_title "Clearing previous release assets"
rm -rf release-assets/*

build_linux_packages linux-x64 amd64 x86_64
build_linux_packages linux-arm64 arm64 aarch64
publish_desktop linux-x64 "$APPIMAGE_PACKAGE_DIR/usr/bin"
publish_desktop osx-x64 "$OSX_X64_PUBLISH_DIR"
publish_desktop osx-arm64 "$OSX_ARM64_PUBLISH_DIR"
publish_desktop win-x64 "$WIN_X64_PUBLISH_DIR"
publish_desktop win-arm64 "$WIN_ARM64_PUBLISH_DIR"

show_title "Building AppImage (linux-x64)"
ARCH=x86_64 ./AppImage-appimagetool.AppImage "$APPIMAGE_PACKAGE_DIR"
mv ./Github_Downloader-x86_64.AppImage release-assets/Github_Downloader-x86_64.AppImage

show_title "Building Windows installer (win-x64)"
makensis win-x64.nsi
show_title "Building Windows installer (win-arm64)"
makensis win-arm64.nsi

show_title "Creating macOS archive (osx-x64)"
zip -r release-assets/github-downloader-osx-x64.zip "$OSX_X64_PUBLISH_DIR"
show_title "Creating macOS archive (osx-arm64)"
zip -r release-assets/github-downloader-osx-arm64.zip "$OSX_ARM64_PUBLISH_DIR"

printf "\nBuild Finished. Press Enter to exit"
read -r _ || true
