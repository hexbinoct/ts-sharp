// Ported from TypeScript v7.1.2: tsc/internal/execute/build/uptodatestatus.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.TsPath;

namespace TsSharp.Execute.Build;

/// <summary>Go: <c>upToDateStatusType</c>.</summary>
internal enum upToDateStatusType : ushort
{
    // Errors:

    /// <summary>config file was not found</summary>
    upToDateStatusTypeConfigFileNotFound = 0,
    /// <summary>found errors during build</summary>
    upToDateStatusTypeBuildErrors = 1,
    /// <summary>did not build because upstream project has errors - and we have option to stop build on upstream errors</summary>
    upToDateStatusTypeUpstreamErrors = 2,

    /// <summary>Its all good, no work to do</summary>
    upToDateStatusTypeUpToDate = 3,

    // Pseudo-builds - touch timestamps, no actual build:

    /// <summary>
    /// The project appears out of date because its upstream inputs are newer than its outputs,
    /// but all of its outputs are actually newer than the previous identical outputs of its (.d.ts) inputs.
    /// This means we can Pseudo-build (just touch timestamps), as if we had actually built this project.
    /// </summary>
    upToDateStatusTypeUpToDateWithUpstreamTypes = 4,
    /// <summary>The project appears up to date and even though input file changed, its text didnt so just need to update timestamps</summary>
    upToDateStatusTypeUpToDateWithInputFileText = 5,

    // Needs build:

    /// <summary>input file is missing</summary>
    upToDateStatusTypeInputFileMissing = 6,
    /// <summary>output file is missing</summary>
    upToDateStatusTypeOutputMissing = 7,
    /// <summary>input file is newer than output file</summary>
    upToDateStatusTypeInputFileNewer = 8,
    /// <summary>build info is out of date as we need to emit some files</summary>
    upToDateStatusTypeOutOfDateBuildInfoWithPendingEmit = 9,
    /// <summary>build info indicates that project has errors and they need to be reported</summary>
    upToDateStatusTypeOutOfDateBuildInfoWithErrors = 10,
    /// <summary>build info options indicate there is work to do based on changes in options</summary>
    upToDateStatusTypeOutOfDateOptions = 11,
    /// <summary>file was root when built but not any more</summary>
    upToDateStatusTypeOutOfDateRoots = 12,
    /// <summary>buildInfo.version mismatch with current ts version</summary>
    upToDateStatusTypeTsVersionOutputOfDate = 13,
    /// <summary>build because --force was specified</summary>
    upToDateStatusTypeForceBuild = 14,

    /// <summary>solution file</summary>
    upToDateStatusTypeSolution = 15,
}

/// <summary>Go: <c>inputOutputName</c>.</summary>
internal sealed class inputOutputName(RootedPath input, RootedFilePath output)
{
    internal readonly RootedPath input = input;
    internal readonly RootedFilePath output = output;
}

/// <summary>Go: <c>fileAndTime</c>.</summary>
internal struct fileAndTime(RootedFilePath file, DateTime time)
{
    internal RootedFilePath file = file;
    internal DateTime time = time;
}

/// <summary>Go: <c>inputOutputFileAndTime</c>.</summary>
internal sealed class inputOutputFileAndTime(fileAndTime input, fileAndTime output)
{
    internal readonly fileAndTime input = input;
    internal readonly fileAndTime output = output;
}

/// <summary>Go: <c>upstreamErrors</c>.</summary>
internal sealed class upstreamErrors(RootedPath @ref, bool refHasUpstreamErrors)
{
    internal readonly RootedPath @ref = @ref;
    internal readonly bool refHasUpstreamErrors = refHasUpstreamErrors;
}

/// <summary>Go: <c>upToDateStatus</c>. data is null, a RootedFilePath, a string or one of the classes above.</summary>
internal sealed class upToDateStatus
{
    internal upToDateStatusType kind;
    internal object data;

    internal bool isError() => kind switch
    {
        upToDateStatusType.upToDateStatusTypeConfigFileNotFound or
        upToDateStatusType.upToDateStatusTypeBuildErrors or
        upToDateStatusType.upToDateStatusTypeUpstreamErrors => true,
        _ => false,
    };

    internal bool isPseudoBuild() => kind switch
    {
        upToDateStatusType.upToDateStatusTypeUpToDateWithUpstreamTypes or
        upToDateStatusType.upToDateStatusTypeUpToDateWithInputFileText => true,
        _ => false,
    };

    internal inputOutputFileAndTime inputOutputFileAndTime() => data as inputOutputFileAndTime;

    internal inputOutputName inputOutputName() => data as inputOutputName;

    internal RootedFilePath oldestOutputFileName()
    {
        if (!isPseudoBuild() && kind != upToDateStatusType.upToDateStatusTypeUpToDate)
        {
            throw new InvalidOperationException("only valid for up to date status of pseudo-build or up to date");
        }

        if (inputOutputFileAndTime() is { } ioft)
        {
            return ioft.output.file;
        }
        if (inputOutputName() is { } ion)
        {
            return ion.output;
        }
        return (RootedFilePath)data;
    }

    internal upstreamErrors upstreamErrors() => (upstreamErrors)data;
}
