#!/bin/bash
# Runs the programs in tests/ and compares what they print with the comments in them:
#   print 1 + 2;   // expect: 3
#   print 1 / 0;   // expect error: Division by zero. [line 1]
# Usage: ./test.sh

cd "$(dirname "$0")" || exit 1
mkdir -p out && javac -d out src/com/lox/*.java || exit 1

passed=0
failed=0

check() { # check <program> <name>
    local wanted wantedErrors wantedCode output errors code
    wanted=$(sed -n 's|.*// expect: ||p' "$1")
    wantedErrors=$(sed -n 's|.*// expect error: ||p' "$1" | paste -s -d ' ' -)
    case "$wantedErrors" in
        "")       wantedCode=0 ;;
        "[line"*) wantedCode=65 ;; # found before the program starts
        *)        wantedCode=70 ;; # found while it runs
    esac

    output=$(java -cp out com.lox.Lox "$1" 2> out/errors.txt)
    code=$?
    errors=$(paste -s -d ' ' out/errors.txt)

    if [ "$output" = "$wanted" ] && [ "$errors" = "$wantedErrors" ] && [ $code = $wantedCode ]; then
        passed=$((passed + 1))
    else
        failed=$((failed + 1))
        echo "FAILED: $2"
        diff <(echo "$wanted") <(echo "$output") | grep '^[<>]' | sed 's/^</  wanted:/; s/^>/  got:   /' | head -6
        [ "$errors" = "$wantedErrors" ] || printf '  wanted: %s\n  got:    %.200s\n' "$wantedErrors" "$errors"
        [ $code = $wantedCode ] || echo "  wanted exit code $wantedCode, got $code"
    fi
}

for program in tests/*.lox; do
    check "$program" "$program"
done

# Every line in mistakes.txt is a program of its own, because the first mistake ends a program
while IFS= read -r line; do
    printf '%s' "$line" > out/line.lox
    check out/line.lox "${line%%  *}"
done < tests/mistakes.txt

echo "$passed passed, $failed failed"
[ $failed = 0 ]
