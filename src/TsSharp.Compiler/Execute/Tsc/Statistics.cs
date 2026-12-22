// Ported from TypeScript v7.1.2: tsc/internal/execute/tsc/statistics.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TsSharp.Core;

namespace TsSharp.Execute.Tsc;

internal struct tableRow
{
    internal string name;
    internal string value;
}

internal sealed class Table
{
    internal readonly List<tableRow> rows = [];

    internal void add(string name, object value)
    {
        if (value is TimeSpan d)
        {
            value = TscUtil.formatDuration(d);
        }
        rows.Add(new tableRow { name = name, value = Convert.ToString(value, CultureInfo.InvariantCulture) });
    }

    internal void print(TextWriter w)
    {
        int nameWidth = 0;
        int valueWidth = 0;
        foreach (var r in rows)
        {
            nameWidth = Math.Max(nameWidth, r.name.Length);
            valueWidth = Math.Max(valueWidth, r.value.Length);
        }

        foreach (var r in rows)
        {
            // Go: fmt.Fprintf(w, "%-*s %*s\n", nameWidth+1, r.name+":", valueWidth, r.value)
            w.Write((r.name + ":").PadRight(nameWidth + 1) + " " + r.value.PadLeft(valueWidth) + "\n");
        }
    }
}

/// <summary>Go: <c>runtime.MemStats</c> (the two fields tsc reports).</summary>
internal readonly struct MemStats
{
    internal readonly ulong Alloc;
    internal readonly ulong Mallocs;

    private MemStats(ulong alloc, ulong mallocs)
    {
        Alloc = alloc;
        Mallocs = mallocs;
    }

    /// <summary>
    /// DIVERGENCE: .NET does not count allocations; Mallocs reports the total bytes allocated by the process instead
    /// (Go: the cumulative count of heap objects allocated). Alloc is the bytes of live heap, as in Go.
    /// </summary>
    internal static MemStats Read() => new((ulong)GC.GetTotalMemory(false), (ulong)GC.GetTotalAllocatedBytes(false));
}

/// <summary>Go: <c>tsc.Statistics</c>.</summary>
public sealed class Statistics
{
    internal bool isAggregate;
    public int Projects;
    public int ProjectsBuilt;
    public int TimestampUpdates;
    internal int files;
    internal int lines;
    internal int identifiers;
    internal int symbols;
    internal int types;
    internal int instantiations;
    internal ulong memoryUsed;
    internal ulong memoryAllocs;
    internal CompileTimes compileTimes;

    public void Report(TextWriter w, ICommandLineTesting testing)
    {
        testing?.OnStatisticsStart(w);
        try
        {
            var table = new Table();
            string prefix = "";

            if (isAggregate)
            {
                prefix = "Aggregate ";
                table.add("Projects in scope", Projects);
                table.add("Projects built", ProjectsBuilt);
                table.add("Timestamps only updates", TimestampUpdates);
            }
            table.add(prefix + "Files", files);
            table.add(prefix + "Lines", lines);
            table.add(prefix + "Identifiers", identifiers);
            table.add(prefix + "Symbols", symbols);
            table.add(prefix + "Types", types);
            table.add(prefix + "Instantiations", instantiations);
            table.add(prefix + "Memory used", (memoryUsed / 1024).ToString(CultureInfo.InvariantCulture) + "K");
            table.add(prefix + "Memory allocs", memoryAllocs.ToString(CultureInfo.InvariantCulture));
            if (compileTimes.ConfigTime != TimeSpan.Zero)
            {
                table.add(prefix + "Config time", compileTimes.ConfigTime);
            }
            if (compileTimes.BuildInfoReadTime != TimeSpan.Zero)
            {
                table.add(prefix + "BuildInfo read time", compileTimes.BuildInfoReadTime);
            }
            table.add(prefix + "Parse time", compileTimes.ParseTime);
            if (compileTimes.bindTime != TimeSpan.Zero)
            {
                table.add(prefix + "Bind time", compileTimes.bindTime);
            }
            if (compileTimes.checkTime != TimeSpan.Zero)
            {
                table.add(prefix + "Check time", compileTimes.checkTime);
            }
            if (compileTimes.emitTime != TimeSpan.Zero)
            {
                table.add(prefix + "Emit time", compileTimes.emitTime);
            }
            if (compileTimes.ChangesComputeTime != TimeSpan.Zero)
            {
                table.add(prefix + "Changes compute time", compileTimes.ChangesComputeTime);
            }
            addContentMapperStatistics(table, prefix);
            table.add(prefix + "Total time", compileTimes.totalTime);
            table.print(w);
        }
        finally
        {
            testing?.OnStatisticsEnd(w);
        }
    }

    internal void addContentMapperStatistics(Table table, string prefix)
    {
        var timings = compileTimes.ContentMapperTimes;
        if (timings.RequestWait != 0)
        {
            table.add(prefix + "Content mapper request wait time", nanoseconds(timings.RequestWait));
        }
        if (timings.Mappers == null)
        {
            return;
        }
        var identities = new string[timings.Mappers.Count];
        timings.Mappers.Keys.CopyTo(identities, 0);
        GoSort.SortFunc<string>(identities, static (a, b) => StringUtil.CompareCodePoints(a, b));
        foreach (var identity in identities)
        {
            var mapper = timings.Mappers[identity];
            ulong initializationCount = mapper.Spawn.Count;
            if (initializationCount != 0)
            {
                table.add(prefix + identity + " initialization time", nanoseconds(mapper.Spawn.Duration + mapper.Initialize.Duration));
            }
            if (mapper.Transform.Count != 0)
            {
                table.add(prefix + identity + " transform time", nanoseconds(mapper.Transform.Duration));
            }
            if (mapper.OpenProject.Count != 0)
            {
                table.add(prefix + identity + " openProject time", nanoseconds(mapper.OpenProject.Duration));
            }
            if (mapper.CloseProject.Count != 0)
            {
                table.add(prefix + identity + " closeProject time", nanoseconds(mapper.CloseProject.Duration));
            }
        }
    }

    /// <summary>Go's time.Duration (nanoseconds) as a TimeSpan.</summary>
    private static TimeSpan nanoseconds(long ns) => TimeSpan.FromTicks(ns / 100);

    public void Aggregate(Statistics stat)
    {
        isAggregate = true;
        compileTimes ??= new CompileTimes();
        // Aggregate statistics
        files += stat.files;
        lines += stat.lines;
        identifiers += stat.identifiers;
        symbols += stat.symbols;
        types += stat.types;
        instantiations += stat.instantiations;
        memoryUsed += stat.memoryUsed;
        memoryAllocs += stat.memoryAllocs;
        compileTimes.ConfigTime += stat.compileTimes.ConfigTime;
        compileTimes.BuildInfoReadTime += stat.compileTimes.BuildInfoReadTime;
        compileTimes.ParseTime += stat.compileTimes.ParseTime;
        compileTimes.bindTime += stat.compileTimes.bindTime;
        compileTimes.checkTime += stat.compileTimes.checkTime;
        compileTimes.emitTime += stat.compileTimes.emitTime;
        compileTimes.ChangesComputeTime += stat.compileTimes.ChangesComputeTime;
    }

    public void SetTotalTime(TimeSpan totalTime)
    {
        compileTimes ??= new CompileTimes();
        compileTimes.totalTime = totalTime;
    }
}

public static partial class TscUtil
{
    internal static string formatDuration(TimeSpan d) => d.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture) + "s";

    internal static int identifierCount(TsSharp.Compiling.Program p)
    {
        int count = 0;
        foreach (var file in p.SourceFiles())
        {
            count += file.IdentifierCount;
        }
        return count;
    }

    internal static Statistics statisticsFromProgram(EmitInput input, MemStats memStats) => new()
    {
        files = input.Program.SourceFiles().Length,
        lines = input.Program.LineCount(),
        identifiers = input.Program.IdentifierCount(),
        symbols = input.Program.SymbolCount(),
        types = input.Program.TypeCount(),
        instantiations = input.Program.InstantiationCount(),
        memoryUsed = memStats.Alloc,
        memoryAllocs = memStats.Mallocs,
        compileTimes = input.CompileTimes,
    };
}
