// Go-oracle source-map tests for the printer (no Go test file corresponds; see below).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The expected outputs were produced by running the Go printer itself: tests/fixtures/sourcemaporacle/
// zz_smoracle_test.go.txt was dropped into a copy of tsc/internal/printer (TypeScript v7.1.2) and run with
// SMORACLE_OUT=out.txt; tocs.py turns out.txt into the rows below. Each case parses the text, prints it with
// SourceMap on and a sourcemap.Generator("main.js", "", "/", CaseSensitive), and records the emitted text and the
// generator's JSON. This covers emitPos / emitSourcePos / the before/after node and token source-map pairs,
// setSourceMapSource (incl. InlineSources) and lineCharacterCache (UTF-16 columns past astral characters).
#nullable disable
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.SourceMap;
using TsSharp.Tests.Parsing;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Printing;

public class PrinterSourceMapTests
{
    public static TheoryData<string, string, string, bool, bool, bool, string> GoOracleCases => new()
    {
        { "var", "let x = 1;", "let x = 1;\n", false, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,IAAI,CAAC,GAAG,CAAC,CAAC\"}" },
        { "function", "// leading\nfunction f(a, b) {\n    /* inner */ return a + b; // trailing\n}\n", "// leading\nfunction f(a, b) {\n    /* inner */ return a + b; // trailing\n}\n", false, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,UAAU;AACV,SAAS,CAAC,CAAC,CAAC,EAAE,CAAC;IACX,WAAW,CAAC,OAAO,CAAC,GAAG,CAAC,CAAC,CAAC,WAAW;AACzC,CAAC\"}" },
        { "class", "/** doc */\nclass C extends B {\n  private x = 1;\n  m(): void { this.x++; }\n  get y() { return 2 }\n}\n", "/** doc */\nclass C extends B {\n    private x = 1;\n    m(): void { this.x++; }\n    get y() { return 2; }\n}\n", false, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,UAAU;AACV,MAAM,CAAE,SAAQ,CAAC;IACf,OAAO,CAAC,CAAC,GAAG,CAAC,CAAC;IACd,CAAC,IAAI,IAAI,GAAG,IAAI,CAAC,CAAC,EAAE,CAAC,CAAC,CAAC;IACvB,IAAI,CAAC,KAAK,OAAO,CAAC,CAAA,CAAC,CAAC;CACrB\"}" },
        { "unicode", "let s = '\uD83D\uDE00'; let t = '\u00E9' + s; // \uD83D\uDE00 comment\nlet u = t;\n", "let s = '\uD83D\uDE00';\nlet t = '\u00E9' + s; // \uD83D\uDE00 comment\nlet u = t;\n", false, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,IAAI,CAAC,GAAG,IAAI,CAAC;AAAC,IAAI,CAAC,GAAG,GAAG,GAAG,CAAC,CAAC,CAAC,aAAa;AAC5C,IAAI,CAAC,GAAG,CAAC,CAAC\"}" },
        { "crlf", "let a = 1;\r\nif (a) {\r\n  a = 2;\r\n} else {\r\n  a = 3;\r\n}\r\n", "let a = 1;\nif (a) {\n    a = 2;\n}\nelse {\n    a = 3;\n}\n", false, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,IAAI,CAAC,GAAG,CAAC,CAAC;AACV,IAAI,CAAC,EAAE,CAAC;IACN,CAAC,GAAG,CAAC,CAAC;AACR,CAAC;KAAM,CAAC;IACN,CAAC,GAAG,CAAC,CAAC;AACR,CAAC\"}" },
        { "jsx", "const e = <div className=\"a\">{x}<span /></div>;\n", "const e = <div className=\"a\">{x}<span /></div>;\n", true, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.tsx\"],\"names\":[],\"mappings\":\"AAAA,MAAM,CAAC,GAAG,CAAC,GAAG,CAAC,SAAS,CAAC,GAAG,CAAC,CAAC,CAAC,CAAC,CAAC,IAAI,CAAC,AAAD,EAAG,EAAE,GAAG,CAAC,CAAC\"}" },
        { "expressions", "a?.b?.[c](d, ...e); new F<T>(g)`h${i}j`; x = y ? z : w; (async () => { await p; })();\n", "a?.b?.[c](d, ...e);\nnew F<T>(g) `h${i}j`;\nx = y ? z : w;\n(async () => { await p; })();\n", false, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,CAAC,EAAE,CAAC,EAAE,CAAC,CAAC,CAAC,CAAC,CAAC,EAAE,GAAG,CAAC,CAAC,CAAC;AAAC,IAAI,CAAC,CAAC,CAAC,EAAE,CAAC,CAAC,CAAA,IAAI,CAAC,GAAG,CAAC;AAAC,CAAC,GAAG,CAAC,CAAC,CAAC,CAAC,CAAC,CAAC,CAAC,CAAC,CAAC,CAAC;AAAC,CAAC,KAAK,IAAI,EAAE,GAAG,MAAM,CAAC,CAAC,CAAC,CAAC,CAAC,EAAE,CAAC\"}" },
        { "detached", "/*! pinned */\n\n// header\n\nlet q = 0;\n", "/*! pinned */\n// header\nlet q = 0;\n", false, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,aAAa;AAEb,SAAS;AAET,IAAI,CAAC,GAAG,CAAC,CAAC\"}" },
        { "inlineSources", "export const v = { a: 1, b: [2, 3] };\n", "export const v = { a: 1, b: [2, 3] };\n", false, true, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,MAAM,CAAC,MAAM,CAAC,GAAG,EAAE,CAAC,EAAE,CAAC,EAAE,CAAC,EAAE,CAAC,CAAC,EAAE,CAAC,CAAC,EAAE,CAAC\",\"sourcesContent\":[\"export const v = { a: 1, b: [2, 3] };\\n\"]}" },
        { "removeComments", "/*! keep */\n\n// drop\nlet r = 1; /* drop */\n", "/*! keep */\nlet r = 1;\n", false, false, true, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,WAAW;AAGX,IAAI,CAAC,GAAG,CAAC,CAAC\"}" },
        { "types", "interface I<T> { a: T; b?: string[] }\ntype U = I<number> | null;\nfunction g<T extends U>(x: T): asserts x is T {}\n", "interface I<T> {\n    a: T;\n    b?: string[];\n}\ntype U = I<number> | null;\nfunction g<T extends U>(x: T): asserts x is T { }\n", false, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,UAAU,CAAC,CAAC,CAAC;IAAI,CAAC,EAAE,CAAC,CAAC;IAAC,CAAC,CAAC,EAAE,MAAM,EAAE,CAAA;CAAE;AACrC,KAAK,CAAC,GAAG,CAAC,CAAC,MAAM,CAAC,GAAG,IAAI,CAAC;AAC1B,SAAS,CAAC,CAAC,CAAC,SAAS,CAAC,EAAE,CAAC,EAAE,CAAC,GAAG,OAAO,CAAC,CAAC,IAAI,CAAC,GAAE,CAAC\"}" },
        { "modules", "import d, { a as b } from './m';\nexport * from './n';\nexport default function () {}\n", "import d, { a as b } from './m';\nexport * from './n';\nexport default function () { }\n", false, false, false, "{\"version\":3,\"file\":\"main.js\",\"sources\":[\"main.ts\"],\"names\":[],\"mappings\":\"AAAA,OAAO,CAAC,EAAE,EAAE,CAAC,IAAI,CAAC,EAAE,MAAM,KAAK,CAAC;AAChC,cAAc,KAAK,CAAC;AACpB,MAAM,CAAC,OAAO,eAAc,CAAC\"}" },
    };

    [Theory]
    [MemberData(nameof(GoOracleCases))]
    public void SourceMapMatchesGoOracle(string name, string text, string output, bool jsx, bool inlineSources, bool removeComments, string sourceMap)
    {
        _ = name;
        var file = ParseTestUtil.ParseTypeScript(text, jsx);
        var gen = SourceMapUtil.NewGenerator("main.js", "", (RootedDirectoryPath)"/", CaseSensitivity.CaseSensitive);
        var p = PrinterUtil.NewPrinter(
            new PrinterOptions { NewLine = NewLineKind.LF, SourceMap = true, InlineSources = inlineSources, RemoveComments = removeComments },
            default(PrintHandlers),
            null);
        var w = PrinterUtil.NewTextWriter("\n", 4);
        p.Write(file.AsNode(), file, w, gen);
        Assert.Equal(output, w.String());
        Assert.Equal(sourceMap, gen.String());
    }
}
