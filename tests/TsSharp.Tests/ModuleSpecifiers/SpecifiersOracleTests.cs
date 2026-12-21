// Go-oracle tests for modulespecifiers (no Go test file corresponds; see below).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The expected outputs were produced by running the Go package itself: tests/fixtures/modulespecifiersoracle/
// zz_msoracle_test.go.txt was dropped into a copy of tsc/internal/modulespecifiers (TypeScript v7.1.2) as
// zz_msoracle_test.go and run with MSORACLE_OUT=out.txt; the rows below are out.txt verbatim. Each scenario is a
// small spec (one "key: value" per line) that both sides turn into the same mock host, options and preferences;
// the result records GetEachFileNameOfModule, GetModuleSpecifiersForFileWithInfo (forAutoImports false and true)
// and GetAllowedEndingsInPreferredOrder. Also covered: ProcessEntrypointEnding over every ending kind,
// GetPackageNameFromDirectory and processEnding over every allowed-endings shape.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.ModuleSpecifiers;
using TsSharp.PackageJsonParsing;
using TsSharp.Symlinks;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.ModuleSpecifiers;

public class SpecifiersOracleTests
{
    private sealed class OracleFile(RootedFilePath fileName, Node[] imports) : SourceFileForSpecifierGeneration
    {
        public PathKey PathKey() => CaseSensitivity.CaseSensitive.PathKey((RootedPath)fileName);
        public RootedFilePath FileName() => fileName;
        public Node[] Imports() => imports;
        public bool IsJS() => false;
    }

    private sealed class OracleHost : ModuleSpecifierGenerationHost
    {
        public RootedDirectoryPath baseDir = (RootedDirectoryPath)"/p";
        public RootedDirectoryPath globalCache;
        public CaseSensitivity caseSensitivity = TsSharp.TsPath.CaseSensitivity.CaseSensitive;
        public KnownSymlinks? symlinkCache;
        public readonly Dictionary<RootedFilePath, bool> files = new();
        public readonly Dictionary<RootedDirectoryPath, InfoCacheEntry> pkgs = new();
        public readonly Dictionary<string, RootedFilePath> resolutions = new();
        public ModuleKind defaultMode;

        public KnownSymlinks? GetSymlinkCache() => symlinkCache;
        public RootedDirectoryPath CommonSourceDirectory() => baseDir;
        public string ContentMapperExtensionForFileName(RootedFilePath fileName) => "";
        public ExtensionRewrite[]? ContentMapperExtensionRewrites() => null;
        public RootedDirectoryPath GetGlobalTypingsCacheLocation() => globalCache;
        public CaseSensitivity CaseSensitivity() => caseSensitivity;
        public RootedDirectoryPath BaseDirectory() => baseDir;
        public SourceOutputAndProjectReference? GetProjectReferenceFromSource(PathKey path) => null;
        public RootedFilePath[]? GetRedirectTargets(PathKey path) => null;
        public RootedFilePath GetSourceOfProjectReferenceIfOutputIncluded(HasFileName file) => file.FileName();
        public bool FileExists(RootedFilePath path) => files.TryGetValue(path, out bool exists) && exists;

        public RootedDirectoryPath GetNearestAncestorDirectoryWithPackageJson(RootedDirectoryPath dirname)
        {
            for (RootedDirectoryPath dir = dirname; ;)
            {
                if (pkgs.ContainsKey(dir))
                {
                    return dir;
                }
                RootedDirectoryPath parent = dir.AsPath().Directory();
                if (parent == dir)
                {
                    return default;
                }
                dir = parent;
            }
        }

        public InfoCacheEntry? GetPackageJsonInfo(RootedFilePath pkgJsonPath) =>
            pkgs.TryGetValue(pkgJsonPath.Directory(), out InfoCacheEntry? entry) ? entry : null;

        public ModuleKind GetDefaultResolutionModeForFile(HasFileName file) => defaultMode;

        public ResolvedModule? GetResolvedModuleFromModuleSpecifier(HasFileName file, Node moduleSpecifier)
        {
            if (!resolutions.TryGetValue(moduleSpecifier.Text(), out RootedFilePath resolved) || resolved.IsEmpty)
            {
                return null;
            }
            return new ResolvedModule { ResolvedFileName = resolved, ResolvedPath = caseSensitivity.PathKey((RootedPath)resolved) };
        }

        public ModuleKind GetModeForUsageLocation(HasFileName file, Node moduleSpecifier) => ResolutionMode.None;
    }

    private static ModuleKind ParseMode(string s) => s switch
    {
        "cjs" => ResolutionMode.CommonJS,
        "esm" => ResolutionMode.ESM,
        _ => ResolutionMode.None,
    };

    private static string GoBool(bool b) => b ? "true" : "false";

    /// <summary>The C# twin of the generator's runScenario (same spec language, same output format).</summary>
    private static string RunScenario(string spec)
    {
        var host = new OracleHost();
        var options = new CompilerOptions();
        var prefs = new UserPreferences();
        var msOptions = new ModuleSpecifierOptions();
        RootedFilePath from = default, to = default;
        var imports = new List<Node>();
        var symlinkLines = new List<(string link, string real)>();
        var excludes = new List<string>();
        NodeFactory factory = AstUtil.NewNodeFactory(default);
        foreach (string line in spec.Split('\n'))
        {
            if (line == "")
            {
                continue;
            }
            int sep = line.IndexOf(": ", StringComparison.Ordinal);
            string key = line[..sep], value = line[(sep + 2)..];
            switch (key)
            {
                case "from": from = (RootedFilePath)value; break;
                case "to": to = (RootedFilePath)value; break;
                case "ci": host.caseSensitivity = CaseSensitivity.CaseInsensitive; break;
                case "baseDir": host.baseDir = (RootedDirectoryPath)value; break;
                case "globalCache": host.globalCache = (RootedDirectoryPath)value; break;
                case "moduleResolution":
                    options.ModuleResolution = value switch
                    {
                        "node16" => ModuleResolutionKind.Node16,
                        "nodenext" => ModuleResolutionKind.NodeNext,
                        "bundler" => ModuleResolutionKind.Bundler,
                        _ => ModuleResolutionKind.Unknown,
                    };
                    break;
                case "module":
                    options.Module = value switch
                    {
                        "commonjs" => ModuleKind.CommonJS,
                        "esnext" => ModuleKind.ESNext,
                        "node16" => ModuleKind.Node16,
                        "nodenext" => ModuleKind.NodeNext,
                        "preserve" => ModuleKind.Preserve,
                        _ => ModuleKind.None,
                    };
                    break;
                case "paths":
                {
                    int arrow = value.IndexOf("=>", StringComparison.Ordinal);
                    options.Paths ??= new OrderedMap<string, string[]?>();
                    options.Paths.Set(value[..arrow], value[(arrow + 2)..].Split(','));
                    break;
                }
                case "pathsBasePath": options.PathsBasePath = (RootedDirectoryPath)value; break;
                case "rootDirs":
                {
                    var dirs = new List<RootedDirectoryPath>();
                    foreach (string d in value.Split(','))
                    {
                        dirs.Add((RootedDirectoryPath)d);
                    }
                    options.RootDirs = dirs.ToArray();
                    break;
                }
                case "allowImportingTsExtensions": options.AllowImportingTsExtensions = Tristate.TSTrue; break;
                case "resolvePackageJsonExports": options.ResolvePackageJsonExports = Tristate.TSFalse; break;
                case "resolvePackageJsonImports": options.ResolvePackageJsonImports = Tristate.TSFalse; break;
                case "configFilePath": options.ConfigFilePath = (RootedFilePath)value; break;
                case "pref": prefs.ImportModuleSpecifierPreference = value; break;
                case "ending": prefs.ImportModuleSpecifierEnding = value; break;
                case "exclude": excludes.Add(value); break;
                case "file": host.files[(RootedFilePath)value] = true; break;
                case "pkg":
                {
                    int arrow = value.IndexOf("=>", StringComparison.Ordinal);
                    (Fields fields, Exception? err) = PackageJsonUtil.Parse(value[(arrow + 2)..]);
                    Assert.Null(err);
                    host.pkgs[(RootedDirectoryPath)value[..arrow]] = new InfoCacheEntry { DirectoryExists = true, Contents = new TsSharp.PackageJsonParsing.PackageJson { Fields = fields, Parseable = true } };
                    break;
                }
                case "symlink":
                {
                    int arrow = value.IndexOf("=>", StringComparison.Ordinal);
                    symlinkLines.Add((value[..arrow], value[(arrow + 2)..]));
                    break;
                }
                case "defaultMode": host.defaultMode = ParseMode(value); break;
                case "overrideMode": msOptions.OverrideImportMode = ParseMode(value); break;
                case "import":
                {
                    int arrow = value.IndexOf("=>", StringComparison.Ordinal);
                    string text = value[..arrow];
                    imports.Add(factory.NewStringLiteral(text, 0));
                    host.resolutions[text] = (RootedFilePath)value[(arrow + 2)..];
                    break;
                }
                default:
                    throw new InvalidOperationException("unknown key " + key);
            }
        }
        if (excludes.Count > 0)
        {
            prefs.AutoImportSpecifierExcludeRegexes = excludes.ToArray();
        }
        host.symlinkCache = SymlinksUtil.NewKnownSymlinks(host.caseSensitivity);
        foreach ((string l, string r) in symlinkLines)
        {
            var link = (RootedDirectoryPath)l;
            var real = (RootedDirectoryPath)r;
            host.symlinkCache.SetDirectory(link, host.caseSensitivity.PathKey(link.AsPath()), new KnownDirectoryLink { Real = real, RealPath = host.caseSensitivity.PathKey(real.AsPath()) });
        }
        var file = new OracleFile(from, imports.ToArray());

        var b = new StringBuilder();
        foreach (ModulePath p in ModuleSpecifiersUtil.GetEachFileNameOfModule(from, to, host, true))
        {
            b.Append($"path {p.FileName} nm={GoBool(p.IsInNodeModules)} redirect={GoBool(p.IsRedirect)}\n");
        }
        foreach (bool forAutoImports in new[] { false, true })
        {
            (ModuleSpecifier[]? specifiers, ResultKind kind) = ModuleSpecifiersUtil.GetModuleSpecifiersForFileWithInfo(file, to, options, host, prefs, msOptions, forAutoImports);
            var parts = new List<string>();
            foreach (ModuleSpecifier s in specifiers.AsSpan())
            {
                parts.Add(s.AsString());
            }
            b.Append($"auto={GoBool(forAutoImports)} kind={(int)kind} [{string.Join(",", parts)}]\n");
        }
        ModuleSpecifierEnding[] ending = ModuleSpecifiersUtil.GetAllowedEndingsInPreferredOrder(prefs, host, options, file, "", ResolutionMode.None);
        var endingParts = new List<string>();
        foreach (ModuleSpecifierEnding e in ending)
        {
            endingParts.Add(((int)e).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        b.Append($"endings [{string.Join(" ", endingParts)}]\n");
        return b.ToString();
    }

    public static TheoryData<string, string, string> Scenarios => new()
    {
        { "relative sibling", "from: /p/src/a.ts\nto: /p/src/b.ts", "path /p/src/b.ts nm=false redirect=false\nauto=false kind=4 [./b]\nauto=true kind=4 [./b]\nendings [0 1 2]\n" },
        { "relative parent", "from: /p/src/x/a.ts\nto: /p/lib/b.d.ts", "path /p/lib/b.d.ts nm=false redirect=false\nauto=false kind=4 [../../lib/b]\nauto=true kind=4 [../../lib/b]\nendings [0 1 2]\n" },
        { "index minimal", "from: /p/src/a.ts\nto: /p/src/dir/index.ts", "path /p/src/dir/index.ts nm=false redirect=false\nauto=false kind=4 [./dir]\nauto=true kind=4 [./dir]\nendings [0 1 2]\n" },
        { "index blocked by sibling file", "from: /p/src/a.ts\nto: /p/src/dir/index.ts\nfile: /p/src/dir.ts", "path /p/src/dir/index.ts nm=false redirect=false\nauto=false kind=4 [./dir/index]\nauto=true kind=4 [./dir/index]\nendings [0 1 2]\n" },
        { "ending js", "from: /p/src/a.ts\nto: /p/src/dir/index.ts\nending: js", "path /p/src/dir/index.ts nm=false redirect=false\nauto=false kind=4 [./dir/index.js]\nauto=true kind=4 [./dir/index.js]\nendings [2 0 1]\n" },
        { "ending index", "from: /p/src/a.ts\nto: /p/src/dir/index.ts\nending: index", "path /p/src/dir/index.ts nm=false redirect=false\nauto=false kind=4 [./dir/index]\nauto=true kind=4 [./dir/index]\nendings [1 0 2]\n" },
        { "mts to mjs", "from: /p/src/a.ts\nto: /p/src/b.mts", "path /p/src/b.mts nm=false redirect=false\nauto=false kind=4 [./b.mjs]\nauto=true kind=4 [./b.mjs]\nendings [0 1 2]\n" },
        { "dmts", "from: /p/src/a.ts\nto: /p/src/b.d.mts", "path /p/src/b.d.mts nm=false redirect=false\nauto=false kind=4 [./b.mjs]\nauto=true kind=4 [./b.mjs]\nendings [0 1 2]\n" },
        { "json", "from: /p/src/a.ts\nto: /p/src/data.json", "path /p/src/data.json nm=false redirect=false\nauto=false kind=4 [./data.json]\nauto=true kind=4 [./data.json]\nendings [0 1 2]\n" },
        { "d.json.ts", "from: /p/src/a.ts\nto: /p/src/data.d.json.ts", "path /p/src/data.d.json.ts nm=false redirect=false\nauto=false kind=4 [./data.json]\nauto=true kind=4 [./data.json]\nendings [0 1 2]\n" },
        { "nodenext esm", "from: /p/src/a.ts\nto: /p/src/b.ts\nmoduleResolution: nodenext\nmodule: nodenext\ndefaultMode: esm", "path /p/src/b.ts nm=false redirect=false\nauto=false kind=4 [./b.js]\nauto=true kind=4 [./b.js]\nendings [2]\n" },
        { "nodenext esm ts ext", "from: /p/src/a.ts\nto: /p/src/b.ts\nmoduleResolution: nodenext\nmodule: nodenext\ndefaultMode: esm\nallowImportingTsExtensions: true", "path /p/src/b.ts nm=false redirect=false\nauto=false kind=4 [./b.ts]\nauto=true kind=4 [./b.ts]\nendings [3 2]\n" },
        { "nodenext cjs", "from: /p/src/a.cts\nto: /p/src/b.cts\nmoduleResolution: nodenext\nmodule: nodenext\ndefaultMode: cjs", "path /p/src/b.cts nm=false redirect=false\nauto=false kind=4 [./b.cjs]\nauto=true kind=4 [./b.cjs]\nendings [0 1 2]\n" },
        { "bundler ts ext", "from: /p/src/a.ts\nto: /p/src/b.tsx\nmoduleResolution: bundler\nmodule: esnext\nallowImportingTsExtensions: true", "path /p/src/b.tsx nm=false redirect=false\nauto=false kind=4 [./b]\nauto=true kind=4 [./b]\nendings [0 1 3 2]\n" },
        { "infer js from imports", "from: /p/src/a.ts\nto: /p/src/b.ts\nimport: ./c.js=>", "path /p/src/b.ts nm=false redirect=false\nauto=false kind=4 [./b.js]\nauto=true kind=4 [./b.js]\nendings [2 0 1]\n" },
        { "infer ts from imports", "from: /p/src/a.ts\nto: /p/src/b.ts\nallowImportingTsExtensions: true\nimport: ./c.ts=>", "path /p/src/b.ts nm=false redirect=false\nauto=false kind=4 [./b.ts]\nauto=true kind=4 [./b.ts]\nendings [3 0 2 1]\n" },
        { "existing import reused", "from: /p/src/a.ts\nto: /p/src/b.ts\nimport: ./bb=>/p/src/b.ts", "path /p/src/b.ts nm=false redirect=false\nauto=false kind=0 [./bb]\nauto=true kind=0 [./bb]\nendings [0 1 2]\n" },
        { "paths wildcard", "from: /p/src/a.ts\nto: /p/src/app/foo.ts\npaths: @app/*=>./src/app/*\nconfigFilePath: /p/tsconfig.json", "path /p/src/app/foo.ts nm=false redirect=false\nauto=false kind=2 [@app/foo]\nauto=true kind=2 [@app/foo]\nendings [0 1 2]\n" },
        { "paths exact", "from: /p/src/x/y/a.ts\nto: /p/src/app/foo.ts\npaths: @foo=>./src/app/foo.ts", "path /p/src/app/foo.ts nm=false redirect=false\nauto=false kind=2 [@foo]\nauto=true kind=2 [@foo]\nendings [0 1 2]\n" },
        { "paths prefer relative shorter", "from: /p/src/app/a.ts\nto: /p/src/app/foo.ts\npaths: @app/*=>./src/app/*", "path /p/src/app/foo.ts nm=false redirect=false\nauto=false kind=4 [./foo]\nauto=true kind=4 [./foo]\nendings [0 1 2]\n" },
        { "paths non-relative pref", "from: /p/src/app/a.ts\nto: /p/src/app/foo.ts\npaths: @app/*=>./src/app/*\npref: non-relative", "path /p/src/app/foo.ts nm=false redirect=false\nauto=false kind=2 [@app/foo]\nauto=true kind=2 [@app/foo]\nendings [0 1 2]\n" },
        { "paths relative pref", "from: /p/src/x/a.ts\nto: /p/src/app/foo.ts\npaths: @app/*=>./src/app/*\npref: relative", "path /p/src/app/foo.ts nm=false redirect=false\nauto=false kind=4 [../app/foo]\nauto=true kind=4 [../app/foo]\nendings [0 1 2]\n" },
        { "paths project-relative", "from: /p/src/x/a.ts\nto: /p/src/app/foo.ts\npaths: @app/*=>./src/app/*\npref: project-relative\nconfigFilePath: /p/tsconfig.json", "path /p/src/app/foo.ts nm=false redirect=false\nauto=false kind=4 [../app/foo]\nauto=true kind=4 [../app/foo]\nendings [0 1 2]\n" },
        { "paths project-relative crossing", "from: /p/src/x/a.ts\nto: /q/app/foo.ts\npaths: @app/*=>/q/app/*\npref: project-relative\nconfigFilePath: /p/src/tsconfig.json", "path /q/app/foo.ts nm=false redirect=false\nauto=false kind=2 [@app/foo]\nauto=true kind=2 [@app/foo]\nendings [0 1 2]\n" },
        { "paths d.ts pattern", "from: /p/src/a.ts\nto: /p/dist/haha.d.ts\npaths: @app/*=>./dist/*.d.ts", "path /p/dist/haha.d.ts nm=false redirect=false\nauto=false kind=2 [@app/haha]\nauto=true kind=2 [@app/haha]\nendings [0 1 2]\n" },
        { "paths dist star", "from: /p/src/a.ts\nto: /p/dist/foo/index.d.ts\npaths: @app/*=>./dist/*", "path /p/dist/foo/index.d.ts nm=false redirect=false\nauto=false kind=2 [@app/foo]\nauto=true kind=2 [@app/foo]\nendings [0 1 2]\n" },
        { "paths excluded", "from: /p/src/a.ts\nto: /p/src/app/foo.ts\npaths: @app/*=>./src/app/*\nexclude: ^@app", "path /p/src/app/foo.ts nm=false redirect=false\nauto=false kind=4 [./app/foo]\nauto=true kind=4 [./app/foo]\nendings [0 1 2]\n" },
        { "exclude regex flags", "from: /p/src/a.ts\nto: /p/src/b.ts\nexclude: /^\\.\\/B/i", "path /p/src/b.ts nm=false redirect=false\nauto=false kind=4 [./b]\nauto=true kind=4 []\nendings [0 1 2]\n" },
        { "exclude invalid regex", "from: /p/src/a.ts\nto: /p/src/b.ts\nexclude: (?=x)\nexclude: [", "path /p/src/b.ts nm=false redirect=false\nauto=false kind=4 [./b]\nauto=true kind=4 [./b]\nendings [0 1 2]\n" },
        { "rootDirs", "from: /p/src/a.ts\nto: /p/gen/b.ts\nrootDirs: /p/src,/p/gen", "path /p/gen/b.ts nm=false redirect=false\nauto=false kind=4 [./b]\nauto=true kind=4 [./b]\nendings [0 1 2]\n" },
        { "node_modules types", "from: /p/src/a.ts\nto: /p/node_modules/pkg/index.d.ts", "path /p/node_modules/pkg/index.d.ts nm=true redirect=false\nauto=false kind=1 [pkg]\nauto=true kind=1 [pkg]\nendings [0 1 2]\n" },
        { "node_modules main via types", "from: /p/src/a.ts\nto: /p/node_modules/pkg/lib/main.d.ts\npkg: /p/node_modules/pkg=>{\"types\":\"./lib/main.d.ts\"}", "path /p/node_modules/pkg/lib/main.d.ts nm=true redirect=false\nauto=false kind=1 [pkg]\nauto=true kind=1 [pkg]\nendings [0 1 2]\n" },
        { "node_modules subpath", "from: /p/src/a.ts\nto: /p/node_modules/pkg/lib/other.d.ts\npkg: /p/node_modules/pkg=>{\"types\":\"./lib/main.d.ts\"}", "path /p/node_modules/pkg/lib/other.d.ts nm=true redirect=false\nauto=false kind=1 [pkg/lib/other]\nauto=true kind=1 [pkg/lib/other]\nendings [0 1 2]\n" },
        { "node_modules @types", "from: /p/src/a.ts\nto: /p/node_modules/@types/scope__pkg/index.d.ts\npkg: /p/node_modules/@types/scope__pkg=>{\"name\":\"@types/scope__pkg\"}", "path /p/node_modules/@types/scope__pkg/index.d.ts nm=true redirect=false\nauto=false kind=1 [@scope/pkg]\nauto=true kind=1 [@scope/pkg]\nendings [0 1 2]\n" },
        { "node_modules exports exact", "from: /p/src/a.ts\nto: /p/node_modules/pkg/dist/index.d.ts\nmoduleResolution: nodenext\nmodule: nodenext\npkg: /p/node_modules/pkg=>{\"exports\":{\".\":{\"types\":\"./dist/index.d.ts\",\"default\":\"./dist/index.js\"}}}", "path /p/node_modules/pkg/dist/index.d.ts nm=true redirect=false\nauto=false kind=1 [pkg]\nauto=true kind=1 [pkg]\nendings [0 1 2]\n" },
        { "node_modules exports pattern", "from: /p/src/a.ts\nto: /p/node_modules/pkg/dist/feat/x.d.ts\nmoduleResolution: bundler\nmodule: esnext\npkg: /p/node_modules/pkg=>{\"exports\":{\"./feat/*\":{\"types\":\"./dist/feat/*.d.ts\"}}}", "path /p/node_modules/pkg/dist/feat/x.d.ts nm=true redirect=false\nauto=false kind=1 [pkg/feat/x]\nauto=true kind=1 [pkg/feat/x]\nendings [0 1 2]\n" },
        { "node_modules exports directory", "from: /p/src/a.ts\nto: /p/node_modules/pkg/dist/feat/x.d.ts\nmoduleResolution: bundler\nmodule: esnext\npkg: /p/node_modules/pkg=>{\"exports\":{\"./feat/\":\"./dist/feat/\"}}", "path /p/node_modules/pkg/dist/feat/x.d.ts nm=true redirect=false\nauto=false kind=1 [pkg/feat/dist/feat/x.js]\nauto=true kind=1 [pkg/feat/dist/feat/x.js]\nendings [0 1 2]\n" },
        { "node_modules exports blocked", "from: /p/src/a.ts\nto: /p/node_modules/pkg/dist/internal.d.ts\nmoduleResolution: bundler\nmodule: esnext\npkg: /p/node_modules/pkg=>{\"exports\":{\".\":\"./dist/index.js\"}}", "path /p/node_modules/pkg/dist/internal.d.ts nm=true redirect=false\nauto=false kind=4 [../node_modules/pkg/dist/internal]\nauto=true kind=4 [../node_modules/pkg/dist/internal]\nendings [0 1 2]\n" },
        { "node_modules exports conditions", "from: /p/src/a.ts\nto: /p/node_modules/pkg/dist/req.d.cts\nmoduleResolution: nodenext\nmodule: nodenext\npkg: /p/node_modules/pkg=>{\"exports\":{\".\":{\"import\":\"./dist/imp.d.mts\",\"require\":\"./dist/req.d.cts\"}}}", "path /p/node_modules/pkg/dist/req.d.cts nm=true redirect=false\nauto=false kind=1 [pkg]\nauto=true kind=1 [pkg]\nendings [0 1 2]\n" },
        { "node_modules typesVersions", "from: /p/src/a.ts\nto: /p/node_modules/pkg/ts4/sub.d.ts\npkg: /p/node_modules/pkg=>{\"typesVersions\":{\"*\":{\"*\":[\"ts4/*\"]}}}", "path /p/node_modules/pkg/ts4/sub.d.ts nm=true redirect=false\nauto=false kind=1 [pkg/sub]\nauto=true kind=1 [pkg/sub]\nendings [0 1 2]\n" },
        { "node_modules nested", "from: /p/src/a.ts\nto: /p/node_modules/a/node_modules/b/index.d.ts", "path /p/node_modules/a/node_modules/b/index.d.ts nm=true redirect=false\nauto=false kind=1 [a/node_modules/b]\nauto=true kind=1 [a/node_modules/b]\nendings [0 1 2]\n" },
        { "node_modules unreachable", "from: /q/src/a.ts\nto: /p/node_modules/pkg/index.d.ts", "path /p/node_modules/pkg/index.d.ts nm=true redirect=false\nauto=false kind=4 [../../p/node_modules/pkg]\nauto=true kind=4 [../../p/node_modules/pkg]\nendings [0 1 2]\n" },
        { "node_modules global cache", "from: /p/src/a.ts\nto: /p/node_modules/pkg/index.d.ts\nglobalCache: /p", "path /p/node_modules/pkg/index.d.ts nm=true redirect=false\nauto=false kind=4 [../node_modules/pkg]\nauto=true kind=4 [../node_modules/pkg]\nendings [0 1 2]\n" },
        { "package imports", "from: /p/src/a.ts\nto: /p/src/internal/x.ts\nmoduleResolution: nodenext\nmodule: nodenext\ndefaultMode: esm\nconfigFilePath: /p/tsconfig.json\npkg: /p=>{\"imports\":{\"#internal/*\":\"./src/internal/*.js\"}}", "path /p/src/internal/x.ts nm=false redirect=false\nauto=false kind=2 [#internal/x]\nauto=true kind=2 [#internal/x]\nendings [2]\n" },
        { "package imports slash key", "from: /p/src/a.ts\nto: /p/src/internal/x.ts\nmoduleResolution: node16\nmodule: node16\ndefaultMode: esm\npkg: /p=>{\"imports\":{\"#/*\":\"./src/*.js\"}}", "path /p/src/internal/x.ts nm=false redirect=false\nauto=false kind=4 [./internal/x.js]\nauto=true kind=4 [./internal/x.js]\nendings [2]\n" },
        { "symlinked package", "from: /p/src/a.ts\nto: /real/pkg/index.d.ts\nsymlink: /p/node_modules/pkg=>/real/pkg", "path /p/node_modules/pkg/index.d.ts nm=true redirect=false\npath /real/pkg/index.d.ts nm=false redirect=false\nauto=false kind=1 [pkg]\nauto=true kind=1 [pkg]\nendings [0 1 2]\n" },
        { "symlinked own package", "from: /real/pkg/src/a.ts\nto: /real/pkg/index.d.ts\nsymlink: /p/node_modules/pkg=>/real/pkg", "path /real/pkg/index.d.ts nm=false redirect=false\nauto=false kind=4 [..]\nauto=true kind=4 [..]\nendings [0 1 2]\n" },
        { "case insensitive", "from: /P/Src/a.ts\nto: /p/src/B.ts\nci: true\nbaseDir: /P", "path /p/src/B.ts nm=false redirect=false\nauto=false kind=4 [./B]\nauto=true kind=4 [./B]\nendings [0 1 2]\n" },
        { "override mode esm", "from: /p/src/a.ts\nto: /p/src/b.ts\nmoduleResolution: nodenext\nmodule: nodenext\ndefaultMode: cjs\noverrideMode: esm", "path /p/src/b.ts nm=false redirect=false\nauto=false kind=4 [./b.js]\nauto=true kind=4 [./b.js]\nendings [0 1 2]\n" },
        { "ignored path only", "from: /p/src/a.ts\nto: /p/node_modules/.pnpm/pkg/index.d.ts", "path /p/node_modules/.pnpm/pkg/index.d.ts nm=true redirect=false\nauto=false kind=1 [.pnpm/pkg]\nauto=true kind=1 [.pnpm/pkg]\nendings [0 1 2]\n" },
        { "windows paths", "from: c:/p/src/a.ts\nto: d:/q/b.ts\nbaseDir: c:/p", "path d:/q/b.ts nm=false redirect=false\nauto=false kind=4 [d:/q/b]\nauto=true kind=4 [d:/q/b]\nendings [0 1 2]\n" },
    };

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Scenario(string name, string spec, string expected)
    {
        _ = name;
        Assert.Equal(expected, RunScenario(spec));
    }

    public static TheoryData<string, int, int, string> EntrypointEndings => new()
    {
        { "pkg", 0, 0, "pkg" },
        { "pkg", 0, 1, "pkg" },
        { "pkg", 0, 2, "pkg" },
        { "pkg", 0, 3, "pkg" },
        { "pkg", 1, 0, "pkg" },
        { "pkg", 1, 1, "pkg" },
        { "pkg", 1, 2, "pkg" },
        { "pkg", 1, 3, "pkg" },
        { "pkg", 2, 0, "pkg" },
        { "pkg", 2, 1, "pkg" },
        { "pkg", 2, 2, "pkg" },
        { "pkg", 2, 3, "pkg" },
        { "pkg/index.d.ts", 0, 0, "pkg/index.d.ts" },
        { "pkg/index.d.ts", 0, 1, "pkg/index.d.ts" },
        { "pkg/index.d.ts", 0, 2, "pkg/index.d.ts" },
        { "pkg/index.d.ts", 0, 3, "pkg/index.d.ts" },
        { "pkg/index.d.ts", 1, 0, "pkg/index.js" },
        { "pkg/index.d.ts", 1, 1, "pkg/index.js" },
        { "pkg/index.d.ts", 1, 2, "pkg/index.js" },
        { "pkg/index.d.ts", 1, 3, "pkg/index.js" },
        { "pkg/index.d.ts", 2, 0, "pkg" },
        { "pkg/index.d.ts", 2, 1, "pkg/index" },
        { "pkg/index.d.ts", 2, 2, "pkg/index.js" },
        { "pkg/index.d.ts", 2, 3, "pkg/index.js" },
        { "pkg/a.d.mts", 0, 0, "pkg/a.d.mts" },
        { "pkg/a.d.mts", 0, 1, "pkg/a.d.mts" },
        { "pkg/a.d.mts", 0, 2, "pkg/a.d.mts" },
        { "pkg/a.d.mts", 0, 3, "pkg/a.d.mts" },
        { "pkg/a.d.mts", 1, 0, "pkg/a.mjs" },
        { "pkg/a.d.mts", 1, 1, "pkg/a.mjs" },
        { "pkg/a.d.mts", 1, 2, "pkg/a.mjs" },
        { "pkg/a.d.mts", 1, 3, "pkg/a.mjs" },
        { "pkg/a.d.mts", 2, 0, "pkg/a.mjs" },
        { "pkg/a.d.mts", 2, 1, "pkg/a.mjs" },
        { "pkg/a.d.mts", 2, 2, "pkg/a.mjs" },
        { "pkg/a.d.mts", 2, 3, "pkg/a.mjs" },
        { "pkg/a.d.cts", 0, 0, "pkg/a.d.cts" },
        { "pkg/a.d.cts", 0, 1, "pkg/a.d.cts" },
        { "pkg/a.d.cts", 0, 2, "pkg/a.d.cts" },
        { "pkg/a.d.cts", 0, 3, "pkg/a.d.cts" },
        { "pkg/a.d.cts", 1, 0, "pkg/a.cjs" },
        { "pkg/a.d.cts", 1, 1, "pkg/a.cjs" },
        { "pkg/a.d.cts", 1, 2, "pkg/a.cjs" },
        { "pkg/a.d.cts", 1, 3, "pkg/a.cjs" },
        { "pkg/a.d.cts", 2, 0, "pkg/a.cjs" },
        { "pkg/a.d.cts", 2, 1, "pkg/a.cjs" },
        { "pkg/a.d.cts", 2, 2, "pkg/a.cjs" },
        { "pkg/a.d.cts", 2, 3, "pkg/a.cjs" },
        { "pkg/a.d.json.ts", 0, 0, "pkg/a.d.json.ts" },
        { "pkg/a.d.json.ts", 0, 1, "pkg/a.d.json.ts" },
        { "pkg/a.d.json.ts", 0, 2, "pkg/a.d.json.ts" },
        { "pkg/a.d.json.ts", 0, 3, "pkg/a.d.json.ts" },
        { "pkg/a.d.json.ts", 1, 0, "pkg/a.json" },
        { "pkg/a.d.json.ts", 1, 1, "pkg/a.json" },
        { "pkg/a.d.json.ts", 1, 2, "pkg/a.json" },
        { "pkg/a.d.json.ts", 1, 3, "pkg/a.json" },
        { "pkg/a.d.json.ts", 2, 0, "pkg/a.json" },
        { "pkg/a.d.json.ts", 2, 1, "pkg/a.json" },
        { "pkg/a.d.json.ts", 2, 2, "pkg/a.json" },
        { "pkg/a.d.json.ts", 2, 3, "pkg/a.json" },
        { "pkg/a.ts", 0, 0, "pkg/a.ts" },
        { "pkg/a.ts", 0, 1, "pkg/a.ts" },
        { "pkg/a.ts", 0, 2, "pkg/a.ts" },
        { "pkg/a.ts", 0, 3, "pkg/a.ts" },
        { "pkg/a.ts", 1, 0, "pkg/a.js" },
        { "pkg/a.ts", 1, 1, "pkg/a.js" },
        { "pkg/a.ts", 1, 2, "pkg/a.js" },
        { "pkg/a.ts", 1, 3, "pkg/a.ts" },
        { "pkg/a.ts", 2, 0, "pkg/a" },
        { "pkg/a.ts", 2, 1, "pkg/a" },
        { "pkg/a.ts", 2, 2, "pkg/a.js" },
        { "pkg/a.ts", 2, 3, "pkg/a.ts" },
        { "pkg/index.tsx", 0, 0, "pkg/index.tsx" },
        { "pkg/index.tsx", 0, 1, "pkg/index.tsx" },
        { "pkg/index.tsx", 0, 2, "pkg/index.tsx" },
        { "pkg/index.tsx", 0, 3, "pkg/index.tsx" },
        { "pkg/index.tsx", 1, 0, "pkg/index.js" },
        { "pkg/index.tsx", 1, 1, "pkg/index.js" },
        { "pkg/index.tsx", 1, 2, "pkg/index.js" },
        { "pkg/index.tsx", 1, 3, "pkg/index.tsx" },
        { "pkg/index.tsx", 2, 0, "pkg" },
        { "pkg/index.tsx", 2, 1, "pkg/index" },
        { "pkg/index.tsx", 2, 2, "pkg/index.js" },
        { "pkg/index.tsx", 2, 3, "pkg/index.tsx" },
        { "pkg/a.mts", 0, 0, "pkg/a.mts" },
        { "pkg/a.mts", 0, 1, "pkg/a.mts" },
        { "pkg/a.mts", 0, 2, "pkg/a.mts" },
        { "pkg/a.mts", 0, 3, "pkg/a.mts" },
        { "pkg/a.mts", 1, 0, "pkg/a.mjs" },
        { "pkg/a.mts", 1, 1, "pkg/a.mjs" },
        { "pkg/a.mts", 1, 2, "pkg/a.mjs" },
        { "pkg/a.mts", 1, 3, "pkg/a.mts" },
        { "pkg/a.mts", 2, 0, "pkg/a" },
        { "pkg/a.mts", 2, 1, "pkg/a" },
        { "pkg/a.mts", 2, 2, "pkg/a.mjs" },
        { "pkg/a.mts", 2, 3, "pkg/a.mts" },
        { "pkg/a.cts", 0, 0, "pkg/a.cts" },
        { "pkg/a.cts", 0, 1, "pkg/a.cts" },
        { "pkg/a.cts", 0, 2, "pkg/a.cts" },
        { "pkg/a.cts", 0, 3, "pkg/a.cts" },
        { "pkg/a.cts", 1, 0, "pkg/a.cjs" },
        { "pkg/a.cts", 1, 1, "pkg/a.cjs" },
        { "pkg/a.cts", 1, 2, "pkg/a.cjs" },
        { "pkg/a.cts", 1, 3, "pkg/a.cts" },
        { "pkg/a.cts", 2, 0, "pkg/a" },
        { "pkg/a.cts", 2, 1, "pkg/a" },
        { "pkg/a.cts", 2, 2, "pkg/a.cjs" },
        { "pkg/a.cts", 2, 3, "pkg/a.cts" },
        { "pkg/index.js", 0, 0, "pkg/index.js" },
        { "pkg/index.js", 0, 1, "pkg/index.js" },
        { "pkg/index.js", 0, 2, "pkg/index.js" },
        { "pkg/index.js", 0, 3, "pkg/index.js" },
        { "pkg/index.js", 1, 0, "pkg/index.js" },
        { "pkg/index.js", 1, 1, "pkg/index.js" },
        { "pkg/index.js", 1, 2, "pkg/index.js" },
        { "pkg/index.js", 1, 3, "pkg/index.js" },
        { "pkg/index.js", 2, 0, "pkg" },
        { "pkg/index.js", 2, 1, "pkg/index" },
        { "pkg/index.js", 2, 2, "pkg/index.js" },
        { "pkg/index.js", 2, 3, "pkg/index.js" },
        { "pkg/a.mjs", 0, 0, "pkg/a.mjs" },
        { "pkg/a.mjs", 0, 1, "pkg/a.mjs" },
        { "pkg/a.mjs", 0, 2, "pkg/a.mjs" },
        { "pkg/a.mjs", 0, 3, "pkg/a.mjs" },
        { "pkg/a.mjs", 1, 0, "pkg/a.mjs" },
        { "pkg/a.mjs", 1, 1, "pkg/a.mjs" },
        { "pkg/a.mjs", 1, 2, "pkg/a.mjs" },
        { "pkg/a.mjs", 1, 3, "pkg/a.mjs" },
        { "pkg/a.mjs", 2, 0, "pkg/a" },
        { "pkg/a.mjs", 2, 1, "pkg/a" },
        { "pkg/a.mjs", 2, 2, "pkg/a.mjs" },
        { "pkg/a.mjs", 2, 3, "pkg/a.mjs" },
        { "pkg/a.json", 0, 0, "pkg/a.json" },
        { "pkg/a.json", 0, 1, "pkg/a.json" },
        { "pkg/a.json", 0, 2, "pkg/a.json" },
        { "pkg/a.json", 0, 3, "pkg/a.json" },
        { "pkg/a.json", 1, 0, "pkg/a.json" },
        { "pkg/a.json", 1, 1, "pkg/a.json" },
        { "pkg/a.json", 1, 2, "pkg/a.json" },
        { "pkg/a.json", 1, 3, "pkg/a.json" },
        { "pkg/a.json", 2, 0, "pkg/a.json" },
        { "pkg/a.json", 2, 1, "pkg/a.json" },
        { "pkg/a.json", 2, 2, "pkg/a.json" },
        { "pkg/a.json", 2, 3, "pkg/a.json" },
    };

    [Theory]
    [MemberData(nameof(EntrypointEndings))]
    public void ProcessEntrypointEnding(string specifier, int ending, int preferred, string expected)
    {
        var host = new OracleHost();
        var file = new OracleFile((RootedFilePath)"/p/src/a.ts", []);
        var entry = new ResolvedEntrypoint { ModuleSpecifier = TsPathUtil.ToModuleSpecifier(specifier), Ending = (Ending)ending };
        ModuleSpecifier result = ModuleSpecifiersUtil.ProcessEntrypointEnding(entry, default, host, new CompilerOptions(), file, [(ModuleSpecifierEnding)preferred]);
        Assert.Equal(expected, result.AsString());
    }

    public static TheoryData<string, string> PackageNamesFromDirectory => new()
    {
        { "/a/node_modules/pkg", "pkg" },
        { "/a/node_modules/pkg/sub", "pkg" },
        { "/a/node_modules/@s/pkg", "@s/pkg" },
        { "/a/node_modules/@s/pkg/x", "@s/pkg" },
        { "/a/node_modules/@s/", "@s" },
        { "/a/node_modules/@s", "@s" },
        { "/a/node_modules/.bin", "" },
        { "/a/b", "" },
        { "/a/node_modules/x/node_modules/y/z", "y" },
    };

    [Theory]
    [MemberData(nameof(PackageNamesFromDirectory))]
    public void GetPackageNameFromDirectory(string path, string expected) =>
        Assert.Equal(expected, ModuleSpecifiersUtil.GetPackageNameFromDirectory((RootedPath)path));

    public static TheoryData<string, string, string> ProcessEndings => new()
    {
        { "./a.ts", "0", "./a" },
        { "./a.ts", "1", "./a" },
        { "./a.ts", "2", "./a.js" },
        { "./a.ts", "3", "./a.ts" },
        { "./a.ts", "3,0,2", "./a.ts" },
        { "./a.ts", "3,2", "./a.ts" },
        { "./a.ts", "2,3", "./a.js" },
        { "./a.d.ts", "0", "./a" },
        { "./a.d.ts", "1", "./a" },
        { "./a.d.ts", "2", "./a.js" },
        { "./a.d.ts", "3", "./a.js" },
        { "./a.d.ts", "3,0,2", "./a" },
        { "./a.d.ts", "3,2", "./a.js" },
        { "./a.d.ts", "2,3", "./a.js" },
        { "./dir/index.ts", "0", "./dir" },
        { "./dir/index.ts", "1", "./dir/index" },
        { "./dir/index.ts", "2", "./dir/index.js" },
        { "./dir/index.ts", "3", "./dir/index.ts" },
        { "./dir/index.ts", "3,0,2", "./dir/index.ts" },
        { "./dir/index.ts", "3,2", "./dir/index.ts" },
        { "./dir/index.ts", "2,3", "./dir/index.js" },
        { "./dir/index.d.ts", "0", "./dir" },
        { "./dir/index.d.ts", "1", "./dir/index" },
        { "./dir/index.d.ts", "2", "./dir/index.js" },
        { "./dir/index.d.ts", "3", "./dir/index.js" },
        { "./dir/index.d.ts", "3,0,2", "./dir/index" },
        { "./dir/index.d.ts", "3,2", "./dir/index.js" },
        { "./dir/index.d.ts", "2,3", "./dir/index.js" },
        { "./a.tsx", "0", "./a" },
        { "./a.tsx", "1", "./a" },
        { "./a.tsx", "2", "./a.js" },
        { "./a.tsx", "3", "./a.tsx" },
        { "./a.tsx", "3,0,2", "./a.tsx" },
        { "./a.tsx", "3,2", "./a.tsx" },
        { "./a.tsx", "2,3", "./a.js" },
        { "./a.mts", "0", "./a.mjs" },
        { "./a.mts", "1", "./a.mjs" },
        { "./a.mts", "2", "./a.mjs" },
        { "./a.mts", "3", "./a.mjs" },
        { "./a.mts", "3,0,2", "./a.mts" },
        { "./a.mts", "3,2", "./a.mts" },
        { "./a.mts", "2,3", "./a.mjs" },
        { "./a.d.mts", "0", "./a.mjs" },
        { "./a.d.mts", "1", "./a.mjs" },
        { "./a.d.mts", "2", "./a.mjs" },
        { "./a.d.mts", "3", "./a.mjs" },
        { "./a.d.mts", "3,0,2", "./a.d.mts" },
        { "./a.d.mts", "3,2", "./a.d.mts" },
        { "./a.d.mts", "2,3", "./a.mjs" },
        { "./a.cts", "0", "./a.cjs" },
        { "./a.cts", "1", "./a.cjs" },
        { "./a.cts", "2", "./a.cjs" },
        { "./a.cts", "3", "./a.cjs" },
        { "./a.cts", "3,0,2", "./a.cts" },
        { "./a.cts", "3,2", "./a.cts" },
        { "./a.cts", "2,3", "./a.cjs" },
        { "./a.js", "0", "./a" },
        { "./a.js", "1", "./a" },
        { "./a.js", "2", "./a.js" },
        { "./a.js", "3", "./a.js" },
        { "./a.js", "3,0,2", "./a.js" },
        { "./a.js", "3,2", "./a.js" },
        { "./a.js", "2,3", "./a.js" },
        { "./a.mjs", "0", "./a.mjs" },
        { "./a.mjs", "1", "./a.mjs" },
        { "./a.mjs", "2", "./a.mjs" },
        { "./a.mjs", "3", "./a.mjs" },
        { "./a.mjs", "3,0,2", "./a.mjs" },
        { "./a.mjs", "3,2", "./a.mjs" },
        { "./a.mjs", "2,3", "./a.mjs" },
        { "./a.json", "0", "./a.json" },
        { "./a.json", "1", "./a.json" },
        { "./a.json", "2", "./a.json" },
        { "./a.json", "3", "./a.json" },
        { "./a.json", "3,0,2", "./a.json" },
        { "./a.json", "3,2", "./a.json" },
        { "./a.json", "2,3", "./a.json" },
        { "./a.d.json.ts", "0", "./a.json" },
        { "./a.d.json.ts", "1", "./a.json" },
        { "./a.d.json.ts", "2", "./a.json" },
        { "./a.d.json.ts", "3", "./a.json" },
        { "./a.d.json.ts", "3,0,2", "./a.json" },
        { "./a.d.json.ts", "3,2", "./a.json" },
        { "./a.d.json.ts", "2,3", "./a.json" },
        { "./a.module.d.css.ts", "0", "./a.module.css" },
        { "./a.module.d.css.ts", "1", "./a.module.css" },
        { "./a.module.d.css.ts", "2", "./a.module.css" },
        { "./a.module.d.css.ts", "3", "./a.module.css" },
        { "./a.module.d.css.ts", "3,0,2", "./a.module.css" },
        { "./a.module.d.css.ts", "3,2", "./a.module.css" },
        { "./a.module.d.css.ts", "2,3", "./a.module.css" },
        { "./a", "0", "./a" },
        { "./a", "1", "./a" },
        { "./a", "2", "./a" },
        { "./a", "3", "./a" },
        { "./a", "3,0,2", "./a" },
        { "./a", "3,2", "./a" },
        { "./a", "2,3", "./a" },
    };

    [Theory]
    [MemberData(nameof(ProcessEndings))]
    public void ProcessEnding(string specifier, string endings, string expected)
    {
        var allowedEndings = new List<ModuleSpecifierEnding>();
        foreach (string e in endings.Split(','))
        {
            allowedEndings.Add((ModuleSpecifierEnding)int.Parse(e, System.Globalization.CultureInfo.InvariantCulture));
        }
        string fileName = specifier.StartsWith("./", StringComparison.Ordinal) ? specifier[2..] : specifier;
        ModuleSpecifier result = ModuleSpecifiersUtil.ProcessEnding(
            TsPathUtil.ToModuleSpecifier(specifier), (RootedFilePath)("/p/src/" + fileName), allowedEndings.ToArray(), new CompilerOptions(), new OracleHost());
        Assert.Equal(expected, result.AsString());
    }
}
