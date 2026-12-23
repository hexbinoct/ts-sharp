// Ported from TypeScript v7.1.2: tsc/internal/project/logging/logtree.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace TsSharp.Projects.Logging;

/// <summary>
/// A log whose entries can have entries of their own, so that work done at the same time does not mix its lines. As with
/// <see cref="Logger"/>, callers write <c>?.</c> where Go calls methods of a nil pointer.
/// </summary>
public sealed class LogTree : LogCollector
{
    private readonly record struct LogEntry(DateTime Time, string Message, LogTree? Child);

    private readonly string name;
    private readonly Lock mu = new();
    private readonly List<LogEntry> logs = [];
    private readonly LogTree root;
    private readonly int level;
    private bool verbose;

    // Only set on root
    private int count;
    private int stringLength;

    public LogTree(string name)
    {
        this.name = name;
        root = this;
    }

    private LogTree(LogTree parent)
    {
        name = "";
        level = parent.level + 1;
        root = parent.root;
        verbose = parent.verbose;
    }

    private void add(string message, LogTree? child)
    {
        // indent + header + message + newline
        Interlocked.Add(ref root.stringLength, level + 15 + message.Length + 1);
        Interlocked.Increment(ref root.count);
        var log = new LogEntry(DateTime.Now, message, child);
        lock (mu)
        {
            logs.Add(log);
        }
    }

    public void Log(string message) => add(message, null);

    public bool IsVerbose() => verbose;

    public void SetVerbose(bool verbose) => this.verbose = verbose;

    public Logger? Verbose() => verbose ? this : null;

    public void Error(string msg) => Log(msg);

    public void Warn(string msg) => Log(msg);

    public void Info(string msg) => Log(msg);

    /// <summary>Adds another tree, which must be complete, as a child.</summary>
    public void Embed(LogTree logs)
    {
        int count = Volatile.Read(ref logs.count);
        Interlocked.Add(ref root.stringLength, Volatile.Read(ref logs.stringLength) + count * level);
        Interlocked.Add(ref root.count, count);
        add(logs.name, logs);
    }

    public LogTree Fork(string message)
    {
        var child = new LogTree(this);
        add(message, child);
        return child;
    }

    public string String()
    {
        if (root != this)
        {
            throw new InvalidOperationException("can only call String on root LogTree");
        }
        string header = $"======== {name} ========\n";
        var builder = new StringBuilder(Volatile.Read(ref stringLength) + header.Length);
        builder.Append(header);
        writeLogsRecursive(builder, 0);
        return builder.ToString();
    }

    private void writeLogsRecursive(StringBuilder builder, int indent)
    {
        foreach (var log in logs)
        {
            builder.Append('\t', indent).Append(LoggingUtil.formatTime(log.Time)).Append(' ').Append(log.Message).Append('\n');
            log.Child?.writeLogsRecursive(builder, indent + 1);
        }
    }
}
