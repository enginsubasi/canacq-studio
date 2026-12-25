#!/usr/bin/env bash
# Builds a package that runs without installing .NET. Usage: build/package.sh win-x64|linux-x64 [output folder]
set -euo pipefail
rid=$1
out=${2:-artifacts}
root=$(cd "$(dirname "$0")/.." && pwd)
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
name="CANAcqStudio-$version-$rid"
mkdir -p "$out"
rm -rf "${out:?}/$name"
dotnet publish "$root/src/CanAcq.App" -c Release -r "$rid" --self-contained -p:PublishReadyToRun=true -p:DebugType=none -o "$out/$name"
rm -f "$out/$name"/*.pdb
cp "$root/LICENSE" "$root/THIRD-PARTY-NOTICES.md" "$root/CHANGELOG.md" "$out/$name/"

# License files that packages bring along.
packages=${NUGET_PACKAGES:-$HOME/.nuget/packages}
for package in avalonia.angle.windows.natives skiasharp harfbuzzsharp "microsoft.netcore.app.runtime.$rid"; do
  for file in "$packages/$package"/*/{LICENSE,LICENSE.txt,LICENSE.TXT,THIRD-PARTY-NOTICES.txt,THIRD-PARTY-NOTICES.TXT}; do
    [ -f "$file" ] || continue
    mkdir -p "$out/$name/licenses/$package"
    cp "$file" "$out/$name/licenses/$package/"
  done
done

cd "$out"
if [[ $rid == win-* ]]; then
  rm -f "$name.zip"
  if command -v zip > /dev/null; then zip -qr "$name.zip" "$name"
  else powershell -NoProfile -Command "Compress-Archive -Path '$name' -DestinationPath '$name.zip'"; fi
else
  tar czf "$name.tar.gz" "$name"
fi
ls -l "$name".*
