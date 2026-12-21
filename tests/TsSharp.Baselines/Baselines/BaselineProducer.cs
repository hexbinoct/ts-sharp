using System.Collections.Generic;
using TsSharp.Baselines.Harness;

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
    /// <param name="kinds">The applicable kinds that were requested; producers may skip the others.</param>
    IReadOnlyDictionary<BaselineKind, string?> Produce(ConfiguredTest test, IReadOnlyCollection<BaselineKind> kinds);
}

/// <summary>Produces nothing for every kind (the starting point: passes exactly where tsgo has no baseline).</summary>
public sealed class NullBaselineProducer : IBaselineProducer
{
    public string Name => "null";

    public IReadOnlyDictionary<BaselineKind, string?> Produce(ConfiguredTest test, IReadOnlyCollection<BaselineKind> kinds) =>
        new Dictionary<BaselineKind, string?>();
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
