"""Generate random tspath oracle inputs (deterministic). Usage: gen_cases.py OUT.json [seed nstrings npairs]; see regenerate.py."""
import json, random, sys

rnd = random.Random(int(sys.argv[2]) if len(sys.argv) > 2 else 20261221)
NSTR = int(sys.argv[3]) if len(sys.argv) > 3 else 260
NPAIR = int(sys.argv[4]) if len(sys.argv) > 4 else 1800

TOKENS = [
    "/", "/", "/", "\\", ".", "..", "./", "../", "a", "b", "B", "src", "Foo", "c:", "C:", "d:", "file://", "FILE://",
    "http://", "//", "localhost", "LOCALHOST", "%3a", "%3A", "^/", "^/untitled/", "^/~ts-uri~/", "custom/",
    "authority", "~ts-uri-escape~", "~ts-uri-spec~", "~ts-uri-no-path~", "node_modules", ".git", ".#", ".ts", ".d.ts",
    ".js", ".json", ".mts", ".d.mts", ".cjs", ".tsx", ".d.css.ts", ".D.TS", "?", "#", "\u0130", "\u00df", "\u212a", "k",
    "\u00e9", "\u00c9", "\u03a3", "\U0001F600", "x", "y.ts", " ", ":", "~", "616263", "2e74", "00",
]

def rand_path(max_tokens=8):
    n = rnd.randint(0, max_tokens)
    return "".join(rnd.choice(TOKENS) for _ in range(n))

def rand_encoded_segment():
    raw = rand_path(3)
    hexs = raw.encode("utf-8").hex()
    if rnd.random() < 0.2:
        hexs = hexs.upper()
    if rnd.random() < 0.1:
        hexs = hexs[:-1]  # odd length
    ext = rnd.choice(["", ".ts", ".d.ts", ".js", "x"])
    prefix = rnd.choice(["~ts-uri-escape~", "~ts-uri-spec~", "~ts-uri-no-path~"])
    return prefix + hexs + "~" + ext

def rand_dynamic():
    parts = ["^/~ts-uri~/" + rnd.choice(["custom", "https", "untitled"]) + "/" + rnd.choice(["authority", "Authority", "ts-nul-authority"])]
    for _ in range(rnd.randint(0, 4)):
        parts.append(rnd.choice([rand_encoded_segment(), "a", "Foo.ts", "", ".", "..", "x\\y"]))
    return "/".join(parts)

ROOTED_DIRS = ["/", "/a", "/a/b", "/Project/src", "c:/", "C:/x", "//server/share", "//server/share/a",
               "file:///", "file:///c:/a", "file://localhost/C:/a", "http://server/base", "http://server/base/a",
               "^/untitled/ts-nul-authority/a", "^/~ts-uri~/custom/authority", "^/~ts-uri~/custom/authority/src",
               "/repo/\u212a", "/repo/k", "/\u0130", "/i"]

strings = set()
while len(strings) < NSTR:
    r = rnd.random()
    if r < 0.15:
        strings.add(rand_dynamic())
    elif r < 0.25:
        strings.add(rand_encoded_segment())
    else:
        strings.add(rand_path())
strings.update(["", "/", ".", "..", "c:", "file:///c:", "file:///c%3a/", "^/", "a/../..", "/a/./b/../c/", "//a//b//"])
strings = sorted(strings)

def pick():
    return rnd.choice(strings)

def pick_dir():
    return rnd.choice(ROOTED_DIRS) if rnd.random() < 0.6 else pick()

ONE = ["GetEncodedRootLength", "GetDirectoryPath", "GetBaseFileName", "NormalizePath", "ResolvePath",
       "GetPathComponents", "ToFileNameLowerCase", "PathIsRelative", "HasExtension", "GetAnyExtensionFromPath",
       "GetAnyExtensionFromPathList", "GetDeclarationFileExtension", "RemoveFileExtension", "RemoveAnyFileExtension",
       "GetDeclarationEmitExtensionForPath", "GetPossibleOriginalInputExtensionForExtension", "TryGetExtensionFromPath",
       "EnsurePathIsNonModuleName", "IsExternalModuleNameRelative", "SplitVolumePath", "TryRootedPathFromNormalized",
       "TryRootedPathFromAbsolute", "TryPathKeyFromCanonical", "EncodeDynamicURIPath", "EncodeDynamicURIDirectoryPath",
       "EncodeDynamicModuleSpecifier", "EncodeDynamicLogicalModuleSpecifier", "DynamicURIPathToModuleSpecifier",
       "DecodeDynamicURIPath", "TryDecodeDynamicURIPath", "DecodeDynamicURIPathForDisk", "EncodeDynamicURINoPath",
       "DecodeDynamicURINoPath", "PathKeyCI", "RootedDirectory", "ExtensionIsTs", "ResolvePathWithoutTrailingDirectorySeparator"]

cases = []
for s in strings:
    for op in ONE:
        cases.append({"op": op, "args": [s]})

for _ in range(NPAIR):
    a, b = pick(), pick()
    d = pick_dir()
    op = rnd.choice(["CombinePaths", "CombinePaths3", "ComparePathsCS", "ComparePathsCI", "ContainsPathCS",
                     "ContainsPathCI", "GetRelativePathToDirectoryOrUrl", "GetRelativePathFromDirectory",
                     "StartsWithDirectoryCS", "StartsWithDirectoryCI", "TrimPrefixCI", "CompareRootedCS",
                     "CompareRootedCI", "ContainsRootedCI", "RelativePathWithinDirectoryCI", "RelativePathFromPathCI",
                     "PathKeyContainsPath", "SplitAtComponent", "SplitAtLastComponent", "SplitFilePathAtComponentCI",
                     "CommonDirectoryOfFilesCI", "GetNormalizedAbsolutePath", "GetNormalizedPathComponents",
                     "ToRootedPath", "ResolveFile", "ResolveDirectory", "TryResolveDirectory", "ChangeExtension",
                     "ChangeFullExtension", "EncodeDynamicURIPathWithSuffix", "ConvertToRelativePath", "ResolvePath2"])
    if op == "CombinePaths3":
        cases.append({"op": "CombinePaths", "args": [a, b, pick()]})
    elif op == "ResolvePath2":
        cases.append({"op": "ResolvePath", "args": [a, b]})
    elif op == "GetRelativePathToDirectoryOrUrl":
        cases.append({"op": op, "args": [a, b, rnd.choice(["true", "false"])]})
    elif op in ("ContainsRootedCI", "RelativePathWithinDirectoryCI", "RelativePathFromPathCI", "ResolveFile",
                "ResolveDirectory", "TryResolveDirectory", "ToRootedPath", "GetNormalizedAbsolutePath", "ConvertToRelativePath"):
        if op in ("ToRootedPath", "GetNormalizedAbsolutePath", "ConvertToRelativePath"):
            cases.append({"op": op, "args": [a, d]})
        elif op in ("ContainsRootedCI", "RelativePathWithinDirectoryCI", "RelativePathFromPathCI"):
            cases.append({"op": op, "args": [d, d + rnd.choice(["", "/", "/x", "/X/y.ts", "x"]) if rnd.random() < 0.5 else pick_dir()]})
        else:
            cases.append({"op": op, "args": [d, a]})
    elif op in ("SplitAtComponent", "SplitAtLastComponent", "SplitFilePathAtComponentCI"):
        comp = rnd.choice(["node_modules", "a", "B", "c:", "src", "\u212a", "Foo.ts", "..", "", "x/y"])
        cases.append({"op": op, "args": [rnd.choice([a, d + "/node_modules/a/node_modules/b.ts", d + "/a/B/k"]), comp]})
    elif op == "CommonDirectoryOfFilesCI":
        cases.append({"op": op, "args": [pick_dir() + "/" + rand_path(3) for _ in range(rnd.randint(0, 4))]})
    elif op in ("ChangeExtension", "ChangeFullExtension"):
        cases.append({"op": op, "args": [a, rnd.choice(["", ".js", "js", ".d.ts", ".X"])]})
    elif op == "EncodeDynamicURIPathWithSuffix":
        cases.append({"op": op, "args": [a, rnd.choice(["", "?q", "#f", "x"])]})
    elif op == "PathKeyContainsPath":
        cases.append({"op": op, "args": [d, rnd.choice([d + "/x", d, a])]})
    else:
        cases.append({"op": op, "args": [a, b]})

with open(sys.argv[1], "w", encoding="utf-8") as f:
    json.dump(cases, f, ensure_ascii=False)
print(len(cases), "cases")
