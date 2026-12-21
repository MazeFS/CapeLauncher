#!/usr/bin/env bash
set -euo pipefail

TARGET_DIR="/home/maze/Projects/Capeland/Launcher"
OUT_FILE="${1:-/home/maze/Projects/Capeland/Launcher_axaml.txt}"

{
  if command -v tree >/dev/null 2>&1; then
    tree -a -I 'bin|obj|.git|node_modules' "$TARGET_DIR"
  else
    find "$TARGET_DIR" -path '*/bin/*' -o -path '*/obj/*' -o -path '*/.git/*' -prune -o -print | sort
  fi

  echo ""
  echo "AXAML ФАЙЛЫ:"
  echo ""

  first=1
  while IFS= read -r -d '' file; do
    if [ "$first" -eq 0 ]; then
      printf "\n\n\n"
    fi
    first=0

    rel_path="${file#"$TARGET_DIR"/}"
    printf "%s\n" "$rel_path"
    cat "$file"
  done < <(find "$TARGET_DIR" -type f -name '*.axaml' -not -path '*/bin/*' -not -path '*/obj/*' -print0 | sort -z)
} > "$OUT_FILE"

echo "Готово: $OUT_FILE"
