// C#-only test: the declaration files of the only kinds of files for which DeclarationTransformer.transformSourceFile walks
// through all expressions, and of one that needs no walk. The expected texts are the output of tsgo 7.1.2.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Bundled;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Transformers;

public class DeclarationWalkTests
{
    [Fact]
    public void CommonJSExportsInNestedBlocks() => AssertDeclarations("common.js", """
        function init() {
            if (true) {
                exports.nested = 1;
            }
            Object.defineProperty(exports, "defined", { value: "x" });
        }
        init();
        exports.top = [1, 2];
        """, """
        export declare var nested: 1;
        export declare var defined: string;
        declare const _exported: number[];
        export { _exported as top };

        """);

    [Fact]
    public void NestedModuleExportsAssignment() => AssertDeclarations("assigned.js", """
        class Box { constructor() { this.width = 1; } }
        (function () {
            module.exports = Box;
        })();
        """, """
        declare const Box_1: typeof Box;
        export = Box_1;
        declare class Box {
            width: number;
            constructor();
        }

        """);

    [Fact]
    public void ExpandoAssignments() => AssertDeclarations("expando.ts", """
        export function outer() { }
        {
            outer.inBlock = 1;
        }
        export const arrow = () => { };
        arrow.first = "a";
        arrow["second"] = 2;
        export namespace N {
            export function inner() { }
            inner.count = 3;
        }
        function hidden() { }
        hidden.x = true;
        export const uses = hidden;
        """, """
        export declare function outer(): void;
        export declare namespace outer {
            var inBlock: number;
        }
        export declare function arrow(): void;
        export declare namespace arrow {
            var first: string;
            var second: number;
        }
        export declare namespace N {
            function inner(): void;
            namespace inner {
                var count: number;
            }
        }
        declare function hidden(): void;
        declare namespace hidden {
            var x: boolean;
        }
        export declare const uses: typeof hidden;
        export {};

        """);

    [Fact]
    public void NothingToCollect() => AssertDeclarations("plain.ts", """
        export function plain() { return { a: 1 }; }
        let o = { b: 1 };
        o.b = 2;
        """, """
        export declare function plain(): {
            a: number;
        };

        """);

    private static void AssertDeclarations(string name, string source, string expected)
    {
        IFS fs = BundledUtil.WrapFS(VfsTestUtil.FromMap(new Dictionary<string, object>(), TsPathUtil.CaseSensitive));
        var fileName = TsPathUtil.RootedFilePathFromNormalized("/src/" + name);
        _ = fs.WriteFile(fileName, source.ReplaceLineEndings("\n"));
        var options = new CompilerOptions
        {
            AllowJs = Tristate.TSTrue,
            Declaration = Tristate.TSTrue,
            EmitDeclarationOnly = Tristate.TSTrue,
            Target = ScriptTarget.ES2015,
            Module = ModuleKind.CommonJS,
            Strict = Tristate.TSTrue,
            OutDir = TsPathUtil.RootedDirectoryPathFromNormalized("/out"),
            NewLine = NewLineKind.LF,
        };
        var config = TsOptionsUtil.NewParsedCommandLine(options, [fileName], null, TsPathUtil.RootedDirectoryPathFromNormalized("/src"), TsPathUtil.CaseSensitive);
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Config = config,
            SingleThreaded = Tristate.TSTrue,
            Host = CompilerUtil.NewCompilerHost(fs, TsPathUtil.RootedDirectoryPathFromNormalized(BundledUtil.LibPath), null, null, null),
        });
        Assert.Null(err);
        var outputs = new List<string>();
        program.Emit(Context.Background, new EmitOptions
        {
            WriteFile = (_, text, _) =>
            {
                outputs.Add(text);
                return null;
            },
        });
        Assert.Equal(expected.ReplaceLineEndings("\n"), Assert.Single(outputs));
    }
}
