// C#-only: checkers of programs that differ in one file share the table of global symbols (Checker/GlobalSymbols.cs), unless the
// file declares some. So after each edit, all files must have the errors that they have in a new session with the same texts.
using System.Collections.Generic;
using System.Linq;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using Xunit;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Tests.Projects;

public sealed class GlobalSymbolsTests
{
    private static readonly string[] s_names = ["/p/src/changed.ts", "/p/src/uses.ts", "/p/src/globals.d.ts", "/p/src/umd.d.ts", "/p/src/m.ts"];

    private static Dictionary<string, object> Files(string changed) => new()
    {
        ["/p/tsconfig.json"] = """{ "compilerOptions": { "strict": true, "module": "esnext", "moduleResolution": "bundler", "lib": ["es2022"], "types": [], "allowUmdGlobalAccess": true }, "include": ["src"] }""",
        ["/p/src/changed.ts"] = changed,
        ["/p/src/uses.ts"] = """
            import { added } from "./m";
            import text from "./a.txt";
            import data from "ambient";
            const a: Shared = { one: 1, two: 2 };
            const b: number = fromModule;
            const c: number = Umd.value;
            export const all = [a, b, c, added, text, data, onlyScript];
            """,
        ["/p/src/globals.d.ts"] = """interface Shared { one: number } declare namespace Merged { const x: 1 } declare module "ambient" { const data: string; export default data; }""",
        ["/p/src/umd.d.ts"] = "export const value: number; export as namespace Umd;",
        ["/p/src/m.ts"] = "export const m = 1;",
    };

    private static List<string> Errors(Program program)
    {
        var result = new List<string>();
        foreach (string name in s_names)
        {
            // By a checker for the errors and one for questions, as in an editor.
            foreach (CheckerLifetime lifetime in (CheckerLifetime[])[CheckerLifetime.Diagnostics, CheckerLifetime.Temporary])
            {
                Context ctx = CoreUtil.WithCheckerLifetime(ProjectTestUtil.WithRequestID(Context.Background), lifetime);
                result.AddRange(program.GetSemanticDiagnostics(ctx, program.GetSourceFile((RootedFilePath)name)).Select(d => $"{name} {d.Pos()} {d.Code()} {d}"));
            }
        }
        return result;
    }

    private static Session Open(string text)
    {
        var (session, _) = ProjectTestUtil.Setup(Files(text));
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///p/src/changed.ts", 1, text, LanguageKind.TypeScript);
        return session;
    }

    private static Program ProgramOf(Session session) => session.GetLanguageService(Context.Background, (DocumentUri)"file:///p/src/changed.ts").GetProgram();

    [Fact]
    public void AfterEachEditAsInANewSession()
    {
        string[] texts =
        [
            "export const x = 1;",
            "export const x = 2;",
            "export {}; declare global { interface Shared { two: number } const fromModule: number }",
            "export const x = 3;",
            "interface Shared { two: string } const onlyScript = 1;",
            "interface Shared { two: number } const onlyScript = 2; class Merged {}",
            "import Alias = Merged; type Shared = 1;",
            "var globalThis = 1;",
            "export {}; declare module './m' { const added: 1 }",
            "declare module '*.txt' { const text: string; export default text } declare module 'ambient' { const more: 1 }",
            "namespace Umd { export const value = 1 }",
            "export const x = onlyScript;",
        ];
        Session session = Open(texts[0]);
        int version = 1;
        foreach (string text in (IEnumerable<string>)[.. texts, .. texts.Reverse()])
        {
            session.DidChangeFile((DocumentUri)"file:///p/src/changed.ts", ++version, [new() { WholeDocument = new TextDocumentContentChangeWholeDocument { Text = text } }]);
            Assert.Equal(Errors(ProgramOf(Open(text))), Errors(ProgramOf(session)));
        }
    }

    [Fact]
    public void AreSharedAsLongAsTheFileHasNone()
    {
        Session session = Open("export const x = 1;");
        Program first = ProgramOf(session);
        Errors(first);
        session.DidChangeFile((DocumentUri)"file:///p/src/changed.ts", 2, [new() { WholeDocument = new TextDocumentContentChangeWholeDocument { Text = "export const x = 2;" } }]);
        Program second = ProgramOf(session);
        Assert.NotSame(first, second);
        Assert.Same(first.GlobalSymbols(), second.GlobalSymbols());
        session.DidChangeFile((DocumentUri)"file:///p/src/changed.ts", 3, [new() { WholeDocument = new TextDocumentContentChangeWholeDocument { Text = "const x = 2;" } }]);
        Assert.NotSame(second.GlobalSymbols(), ProgramOf(session).GlobalSymbols());
    }
}
