#!/bin/sh
# publish.sh - build the deployable OpenInform.Server artifacts.
#
# Produces, under dist/:
#   <rid>/            self-contained single-app publish for that RID
#   openinform-<version>-<rid>.tgz   tarball of the above
#
# RIDs are linux-x64 and linux-arm64, glibc only (no musl RIDs).
#
# Usage: ./publish.sh [rid ...]   (default: linux-x64 linux-arm64)
# Cross-publish from macOS works; the produced binaries only run on Linux.

set -e

cd "$(dirname "$0")"

VERSION=$(git describe --tags --always --dirty 2>/dev/null || date +%Y%m%d)
DIST=dist
RIDS="${*:-linux-x64 linux-arm64}"

for rid in $RIDS
do
	case "$rid" in
	linux-x64|linux-arm64) ;;
	*) echo "publish.sh: unsupported RID '$rid' (glibc RIDs only)" >&2; exit 1 ;;
	esac

	echo ">>> publish: $rid (self-contained, Release)"
	rm -rf "$DIST/$rid"
	# Runtime lockfiles stay under obj/ so publishing leaves tracked locks unchanged.
	dotnet restore OpenInform.sln -r "$rid" \
		'-p:NuGetLockFilePath=$(MSBuildProjectDirectory)/obj/packages.lock.json'
	dotnet publish src/OpenInform.Server -c Release -r "$rid" --self-contained --no-restore \
		-p:PublishSingleFile=false \
		-o "$DIST/$rid"
	dotnet publish tools/OpenInform.SshBroker.Host -c Release -r "$rid" --self-contained --no-restore \
		-p:PublishSingleFile=false \
		-o "$DIST/$rid"

	cp LICENSE NOTICE THIRD_PARTY_NOTICES.md "$DIST/$rid/"
	cp -R licenses "$DIST/$rid/"
	tar -czf "$DIST/openinform-$VERSION-$rid.tgz" -C "$DIST" "$rid"
	echo ">>> publish: $DIST/openinform-$VERSION-$rid.tgz"
done

du -sh "$DIST"/*/
