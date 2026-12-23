// GoToEachMarker is ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Fourslash;

/// <summary>
/// Tests of the harness itself. The runner runs them before all others: a harness that finds no mistakes would look like
/// a language service without any.
/// </summary>
internal static class SelfTests
{
    /// <summary>Returns what is wrong, or an empty list.</summary>
    internal static List<string> Run()
    {
        var problems = new List<string>();
        void check(string name, bool isRight, string detail = "")
        {
            if (!isRight) problems.Add($"{name}: {detail}");
        }

        // Expectations that hold, and the same ones with a mistake in them.
        passes("CurrentLine", static (f, t) => f.VerifyCurrentLineContent(t, "let first = 1;"));
        fails("CurrentLine", static (f, t) => f.VerifyCurrentLineContent(t, "let first = 2;"));
        passes("NoErrors", static (f, t) => f.VerifyNoErrors(t), "let a: number = 1;");
        fails("NoErrors", static (f, t) => f.VerifyNoErrors(t), "let a: number = '';");
        passes("NumberOfErrors", static (f, t) => f.VerifyNumberOfErrorsInCurrentFile(t, 1), "let a: number = '';");
        fails("NumberOfErrors", static (f, t) => f.VerifyNumberOfErrorsInCurrentFile(t, 2), "let a: number = '';");
        passes("Edit", static (f, t) =>
        {
            f.GoToMarker(t, "end");
            f.Insert(t, "\nlet a: number = '';");
            f.VerifyNumberOfErrorsInCurrentFile(t, 1);
            f.VerifyCurrentFileContent(t, "let first = 1;\nlet a: number = '';");
        }, "let first = 1;/*end*/");
        fails("MissingMarker", static (f, t) => f.GoToMarker(t, "nowhere"));
        // There is no reference file with this name.
        fails("Baseline", static (f, t) => f.VerifyBaselineNonSuggestionDiagnostics(t));
        File.Delete(Path.Combine(BaselineFiles.LocalDirectory, "fourslash", "syntaxandSemanticDiagnostics", "fourslashSelfTestBaseline.baseline"));

        T unported = run("Unported", static (_, _) => throw new NotImplementedException("port: something"));
        check("Unported", unported.NotImplemented == "port: something" && unported.Failures.Count == 0, "is not counted as not implemented");
        T crash = run("Crash", static (_, _) => throw new InvalidOperationException("a mistake"));
        check("Crash", crash.Failures.Count == 1, "is not a failure");

        TestGoToEachMarker(check);
        return problems;

        T run(string name, Action<FourslashTest, T> body, string content = "let first = 1;")
        {
            var t = new T("TestFourslashSelfTest" + name, "");
            t.Execute(t =>
            {
                using FourslashTest f = FourslashTest.NewFourslash(t, null, content);
                body(f, t);
            });
            return t;
        }
        void passes(string name, Action<FourslashTest, T> body, string content = "let first = 1;")
        {
            T t = run(name, body, content);
            check(name, t.Failures.Count == 0 && t.NotImplemented is null, "fails: " + string.Join('\n', t.Failures) + t.NotImplemented);
        }
        void fails(string name, Action<FourslashTest, T> body, string content = "let first = 1;")
        {
            T t = run(name, body, content);
            check(name, t.Failures.Count > 0 && t.NotImplemented is null, "a wrong expectation does not fail " + t.NotImplemented);
        }
    }

    private static void TestGoToEachMarker(Action<string, bool, string> check)
    {
        (string name, string[]? selected, string[] want)[] cases =
        [
            ("all", null, ["first", "second", "third"]),
            ("empty", [], ["first", "second", "third"]),
            ("subset", ["second"], ["second"]),
            ("ordered duplicates", ["third", "first", "third"], ["third", "first", "third"]),
        ];
        foreach ((string name, string[]? selected, string[] want) in cases)
        {
            var visited = new List<string>();
            bool navigated = true;
            var t = new T("TestGoToEachMarker", "fourslash_test.go");
            t.Execute(t =>
            {
                using FourslashTest f = FourslashTest.NewFourslash(t, null, "const /*first*/x = /*second*/1; /*third*/");
                f.GoToEachMarker(t, selected, (marker, index) =>
                {
                    navigated &= index == visited.Count && f.IsAt(marker);
                    visited.Add(marker.Name!);
                    f.SelectForTest(default(Position));
                });
            });
            check("GoToEachMarker/" + name, t.Failures.Count == 0 && navigated && string.Join(' ', visited) == string.Join(' ', want), string.Join(' ', visited));
        }
    }
}
