using System;
using System.Collections.Generic;
using TsSharp.Baselines.Harness;
using TsSharp.Core;

namespace TsSharp.Baselines.Baselines;

/// <summary>
/// Produces the baseline texts for one configured test. Implementations compile the test (eventually with the
/// ts-sharp compiler) and render each requested kind exactly as tsgo's tsbaseline package does. A kind that is
/// missing from the result, or mapped to null, means "no content" (Go: <c>baseline.NoContent</c>): the reference file
/// must then be absent. Line endings are the producer's responsibility (see <see cref="BaselineText"/>): the writer
/// stores the text byte for byte, as tsgo does.
/// </summary>
public interface IBaselineProducer
{
    string Name { get; }

    /// <param name="test">The configured test (units, options, configuration).</param>
    /// <param name="kinds">The requested kinds; producers may skip the others.</param>
    /// <param name="ctx">Cancelled when the test file runs out of time.</param>
    ProducedBaselines Produce(ConfiguredTest test, IReadOnlySet<BaselineKind> kinds, Context ctx);
}

/// <summary>What a producer made of one configured test.</summary>
public sealed class ProducedBaselines
{
    /// <summary>Kind → text; null (or a missing kind) means NoContent.</summary>
    public Dictionary<BaselineKind, string?> Texts { get; } = [];

    /// <summary>Kinds whose baseline function threw (Go: the subtest panicked; no baseline is written).</summary>
    public Dictionary<BaselineKind, Exception> Crashes { get; } = [];

    /// <summary>Kinds produced while a part of the pipeline that is not ported yet was skipped (declaration emit,
    /// incremental programs): they are compared as usual but counted separately.</summary>
    public HashSet<BaselineKind> Approximate { get; } = [];

    /// <summary>Set when the harness stopped before any baseline (Go: t.Skip / t.Fatal in runSingleConfigTest).</summary>
    public string? NoBaselines { get; set; }
}

/// <summary>Produces nothing for every kind (the starting point: passes exactly where tsgo has no baseline).</summary>
public sealed class NullBaselineProducer : IBaselineProducer
{
    public string Name => "null";

    public ProducedBaselines Produce(ConfiguredTest test, IReadOnlySet<BaselineKind> kinds, Context ctx) => new();
}

/// <summary>Text conventions of tsgo's baselines.</summary>
public static class BaselineText
{
    /// <summary>testutil/baseline/baseline.go: NoContent — returned by a baseline function that has nothing to write.</summary>
    public const string NoContent = "<no content>";

    /// <summary>tsbaseline/error_baseline.go: harnessNewLine. The baseline functions write "\r\n" explicitly; text
    /// copied from inputs (test file contents, which the harness joins with "\n", and compiler output, which uses
    /// the test's newLine option, CRLF by default) keeps its own line endings.</summary>
    public const string HarnessNewLine = "\r\n";
}
