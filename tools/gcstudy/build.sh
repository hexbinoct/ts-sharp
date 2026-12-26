#!/bin/sh
# Usage: build.sh RUNTIME OUT. RUNTIME is a checkout of dotnet/runtime at the version of the program (src/coreclr/gc is enough).
set -e
here=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$2"
flags="-std=c++20 -O2 -g -Wall -march=x86-64-v3"
${CXX:-clang++} $flags -Wno-unused-value -Wno-excessive-regsave -Wno-inconsistent-missing-override -fno-omit-frame-pointer -fno-exceptions -fvisibility=hidden -shared -fPIC \
    -I"$here" -I"$1/src/coreclr/gc" "$here/recorder.cpp" -o "$2/gcstudy.so"
for program in analyze simulate markbench; do
    [ ! -f "$here/$program.cpp" ] || ${CXX:-clang++} $flags -O3 -pthread "$here/$program.cpp" -o "$2/$program"
done
