#!/usr/bin/env bash
# Reports view model properties that no XAML binding reaches, and bindings that
# reach no property.
#
# Exists because a panel was once reported as shipped while its markup had
# silently failed to apply, and because a caveat that qualified every usage
# claim in the window turned out to be bound nowhere. Neither is a compile
# error, and neither shows up in a view model test.
set -u

cd "$(dirname "$0")/.." || exit 1

XAML=src/DevStorage.App/MainWindow.xaml
VMS=src/DevStorage.App/ViewModels

bound=$(mktemp)
fields=$(mktemp)
trap 'rm -f "$bound" "$fields"' EXIT

grep -oE '\{Binding [A-Za-z][A-Za-z0-9_.]*' "$XAML" \
  | sed 's/{Binding //; s/^DataContext\.//' | sort -u > "$bound"

grep -hoE 'private [^ ]+ _[a-z][A-Za-z0-9_]*' "$VMS"/*.cs \
  | grep -oE '_[a-z][A-Za-z0-9_]*$' | sed 's/^_//' | sort -u > "$fields"

status=0

echo "Bindings that resolve to nothing:"
found=0
while read -r name; do
  base="${name%%Command}"
  lower="$(echo "${base:0:1}" | tr 'A-Z' 'a-z')${base:1}"

  if ! grep -rqE "(public [^ ]+ ${name}\b)|(private [^ ]+ _${lower}\b)|(private (async )?(Task|void) ${base}(Async)?\()|(\b${name}\b *(\{ get|=>))" \
        "$VMS"/ src/DevStorage.App/*.cs 2>/dev/null; then
    echo "  $name"
    found=1
    status=1
  fi
done < "$bound"
[ $found -eq 0 ] && echo "  (none)"

echo
echo "Properties no binding reaches:"
found=0
while read -r f; do
  P="$(echo "${f:0:1}" | tr 'a-z' 'A-Z')${f:1}"
  grep -qx "$P" "$bound" || { echo "  $P"; found=1; }
done < "$fields"
[ $found -eq 0 ] && echo "  (none)"

echo
echo "Note: plain private fields and properties consumed only by other"
echo "properties show in the second list and are not necessarily faults."

exit $status
