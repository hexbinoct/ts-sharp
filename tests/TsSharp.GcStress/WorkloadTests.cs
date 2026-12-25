using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TsSharp.GcStress;

/// <summary>Small programs of the kind that ts-sharp is: their results are known, however the objects behind them are managed.</summary>
internal static class WorkloadTests
{
    public static readonly Test[] All =
    [
        new("workload.expressions", Expressions),
        new("workload.trees", Trees),
        new("workload.dictionaries", Dictionaries),
        new("workload.text", Text),
        new("workload.parallel-phases", ParallelPhases),
        new("workload.projects", Projects),
        new("workload.immutable", Immutable),
    ];

    // Expressions: print, scan, parse, bind parents, evaluate, print again.

    private abstract class Expression
    {
        public Expression? Parent;
        public (int Start, int End) Range;
        public abstract long Evaluate();
        public abstract void Print(StringBuilder to);
        public abstract IEnumerable<Expression> Children { get; }
    }

    private sealed class Number(long value) : Expression
    {
        public override long Evaluate() => value;
        public override void Print(StringBuilder to) => to.Append(value.ToString(CultureInfo.InvariantCulture));
        public override IEnumerable<Expression> Children => [];
    }

    private sealed class Binary(Expression left, char op, Expression right) : Expression
    {
        public override long Evaluate() => op switch
        {
            '+' => unchecked(left.Evaluate() + right.Evaluate()),
            '-' => unchecked(left.Evaluate() - right.Evaluate()),
            _ => unchecked(left.Evaluate() * right.Evaluate()),
        };
        public override void Print(StringBuilder to)
        {
            to.Append('(');
            left.Print(to);
            to.Append(' ').Append(op).Append(' ');
            right.Print(to);
            to.Append(')');
        }
        public override IEnumerable<Expression> Children
        {
            get
            {
                yield return left;
                yield return right;
            }
        }
    }

    private sealed class List(ImmutableArray<Expression> items) : Expression
    {
        public override long Evaluate() => items.Aggregate(0L, (sum, item) => unchecked(sum * 31 + item.Evaluate()));
        public override void Print(StringBuilder to)
        {
            to.Append('[');
            foreach (var item in items)
            {
                item.Print(to);
                to.Append(';');
            }
            to.Append(']');
        }
        public override IEnumerable<Expression> Children => items;
    }

    private static Expression Build(Rng rng, int depth)
    {
        if (depth == 0 || rng.OneIn(10))
        {
            return new Number(rng.Next(1000));
        }
        if (rng.OneIn(5))
        {
            return new List([.. Enumerable.Range(0, rng.Next(6)).Select(_ => Build(rng, depth - 1))]);
        }
        return new Binary(Build(rng, depth - 1), "+-*"[rng.Next(3)], Build(rng, depth - 1));
    }

    private ref struct Parser(ReadOnlySpan<char> text)
    {
        private readonly ReadOnlySpan<char> _text = text;
        private int _at;

        public Expression Parse()
        {
            int start = _at;
            Expression result;
            if (_text[_at] == '(')
            {
                _at++;
                var left = Parse();
                char op = _text[_at + 1];
                _at += 3;
                var right = Parse();
                _at++;
                result = new Binary(left, op, right);
            }
            else if (_text[_at] == '[')
            {
                _at++;
                var items = ImmutableArray.CreateBuilder<Expression>();
                while (_text[_at] != ']')
                {
                    items.Add(Parse());
                    _at++;
                }
                _at++;
                result = new List(items.ToImmutable());
            }
            else
            {
                while (_at < _text.Length && char.IsAsciiDigit(_text[_at])) _at++;
                result = new Number(long.Parse(_text[start.._at], CultureInfo.InvariantCulture));
            }
            result.Range = (start, _at);
            foreach (var child in result.Children)
            {
                child.Parent = result;
            }
            return result;
        }
    }

    private static void Expressions(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(25); i > 0; i--)
            {
                var tree = Build(rng, 13);
                long value = tree.Evaluate();
                var text = new StringBuilder();
                tree.Print(text);
                string printed = text.ToString();
                tree = null;
                var parsed = new Parser(printed).Parse();
                if (rng.OneIn(4))
                {
                    Heap.Some(rng);
                }
                Check.Equal(value, parsed.Evaluate(), "the value of an expression that was printed and parsed");
                text.Clear();
                parsed.Print(text);
                Check.That(text.Equals(printed), "an expression was printed differently after it was parsed");
                var stack = new Stack<Expression>([parsed]);
                while (stack.TryPop(out var node))
                {
                    foreach (var child in node.Children)
                    {
                        Check.That(child.Parent == node && child.Range.Start > node.Range.Start && child.Range.End < node.Range.End, "the parent of an expression changed");
                        stack.Push(child);
                    }
                }
            }
        });
    }

    private sealed class Tree(Tree? left, Tree? right)
    {
        public int Count => 1 + (left?.Count ?? 0) + (right?.Count ?? 0);
        public static Tree Build(int depth) => depth == 0 ? new(null, null) : new(Build(depth - 1), Build(depth - 1));
    }

    /// <summary>The usual benchmark: many trees that die, next to one that stays.</summary>
    private static void Trees(Run run)
    {
        var kept = Tree.Build(18);
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(60); i > 0; i--)
            {
                int depth = rng.Between(4, 15);
                Check.Equal((2 << depth) - 1, Tree.Build(depth).Count, "the size of a tree");
            }
        });
        Check.Equal((2 << 18) - 1, kept.Count, "the size of the tree that was kept");
    }

    private static void Dictionaries(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var actual = new Dictionary<string, List<string>>();
            var expected = new int[3000];
            for (int i = run.Scale(150_000); i > 0; i--)
            {
                int key = rng.Next(expected.Length);
                string name = "key" + key;
                if (rng.OneIn(50))
                {
                    actual.Remove(name);
                    expected[key] = 0;
                }
                else
                {
                    if (!actual.TryGetValue(name, out var values))
                    {
                        actual[name] = values = [];
                    }
                    Check.Equal(expected[key], values.Count, "the length of a list in a dictionary");
                    values.Add(name + "/" + expected[key]++);
                }
                if (rng.OneIn(30_000))
                {
                    Heap.Some(rng);
                }
            }
            foreach (var (name, values) in actual)
            {
                for (int i = 0; i < values.Count; i++)
                {
                    Check.That(values[i] == name + "/" + i, "a string in a list in a dictionary changed");
                }
            }
        });
    }

    private static void Text(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(15); i > 0; i--)
            {
                var lines = Enumerable.Range(0, 2000).Select(n => $"{n}: {new string((char)('a' + n % 26), n % 90)}").ToArray();
                string joined = string.Join('\n', lines);
                byte[] encoded = Encoding.UTF8.GetBytes(joined);
                string decoded = Encoding.UTF8.GetString(encoded);
                if (rng.OneIn(3))
                {
                    Heap.Some(rng);
                }
                string[] split = decoded.Split('\n');
                Check.That(split.AsSpan().SequenceEqual(lines), "lines that were joined, encoded, decoded and split are different");
                var groups = split.GroupBy(l => l[^1]).OrderBy(g => g.Key).Select(g => (g.Key, Count: g.Count())).ToList();
                Check.Equal(lines.Length, groups.Sum(g => g.Count), "the number of lines in all groups");
                string upper = decoded.Replace("a", "bb").ToUpperInvariant();
                Check.Equal(decoded.Length + decoded.Count(c => c == 'a'), upper.Length, "the length of a string after a replacement");
            }
        });
    }

    /// <summary>Like a compilation: files in parallel, then tables that all threads read, then more work on top.</summary>
    private static void ParallelPhases(Run run)
    {
        ulong seed = run.Rng.Next();
        for (int round = run.Scale(3); round > 0; round--)
        {
            var files = new Expression[60];
            Parallel.For(0, files.Length, i => files[i] = Build(new Rng(seed + (ulong)i), 13));
            var values = new Dictionary<Expression, long>(ReferenceEqualityComparer.Instance);
            foreach (var file in files)
            {
                foreach (var child in file.Children)
                {
                    values[child] = child.Evaluate();
                }
            }
            Heap.Some(run.Rng);
            var texts = files.AsParallel().AsOrdered().Select(file =>
            {
                foreach (var child in file.Children)
                {
                    Check.Equal(child.Evaluate(), values[child], "a value in a table that all threads read");
                }
                var text = new StringBuilder();
                file.Print(text);
                return text.ToString();
            }).ToArray();
            for (int i = 0; i < files.Length; i++)
            {
                var again = new StringBuilder();
                Build(new Rng(seed + (ulong)i), 13).Print(again);
                Check.That(again.Equals(texts[i]), "a tree that was printed in parallel is different");
            }
        }
    }

    private sealed class Project
    {
        public Expression[] Files = [];
        public long[] Values = [];
        public readonly List<string> Users = [];
        public bool IsDone;
    }

    /// <summary>
    /// Like "-b": several projects at a time, each with threads of its own, that wait for others, use what those have made, add to tables that
    /// all share, and die. At the end of each, someone asks for a collection "if it is worth it" while the others go on.
    /// </summary>
    private static void Projects(Run run)
    {
        int count = run.Scale(60);
        var projects = new Project?[count];
        for (int i = 0; i < count; i++)
        {
            projects[i] = new Project();
        }
        var names = new ConcurrentDictionary<string, int[]>();
        ulong seed = run.Rng.Next();
        int next = -1;
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i; (i = Interlocked.Increment(ref next)) < count;)
            {
                int number = i;
                var mine = projects[i]!;
                var needed = new List<Project>();
                for (int back = 1; back <= 6; back += rng.Between(1, 3))
                {
                    if (i >= back && Volatile.Read(ref projects[i - back]) is { } other)
                    {
                        needed.Add(other);
                    }
                }
                foreach (var other in needed)
                {
                    lock (other)
                    {
                        while (!other.IsDone)
                        {
                            Check.That(Monitor.Wait(other, 60_000), "a project does not end");
                        }
                        other.Users.Add("project " + i); // old -> new
                    }
                }
                var files = new Expression[8];
                Parallel.For(0, files.Length, file =>
                {
                    files[file] = Build(new Rng(seed + (ulong)(number * 100 + file)), 11);
                    foreach (var other in needed)
                    {
                        Check.Equal(other.Values[file], other.Files[file].Evaluate(), "the value of a file of another project");
                    }
                    for (int n = 0; n < 200; n++)
                    {
                        int value = (number * 31 + file * 7 + n) % 5000;
                        Check.Equal(value, names.GetOrAdd("name" + value, static (_, v) => [v], value)[0], "a value in a table that all projects share");
                    }
                });
                mine.Values = [.. files.Select(f => f.Evaluate())];
                mine.Files = files;
                lock (mine)
                {
                    mine.IsDone = true;
                    Monitor.PulseAll(mine);
                }
                if (i >= 10)
                {
                    Volatile.Write(ref projects[i - 10], null);
                }
                foreach (var other in needed)
                {
                    lock (other)
                    {
                        Check.That(other.Users.TrueForAll(u => u.StartsWith("project ", StringComparison.Ordinal)), "a string in a list of another project changed");
                    }
                }
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: true);
                if (i % 5 == 0)
                {
                    names.Clear();
                }
            }
        });
    }

    private static void Immutable(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var versions = new List<(ImmutableDictionary<int, string> Map, int[] Values)>();
            var map = ImmutableDictionary<int, string>.Empty;
            var values = new int[500];
            for (int i = run.Scale(20_000); i > 0; i--)
            {
                int key = rng.Next(values.Length);
                map = map.SetItem(key, i.ToString());
                values[key] = i;
                if (rng.OneIn(400))
                {
                    versions.Add((map, (int[])values.Clone()));
                    if (versions.Count > 20)
                    {
                        versions.RemoveAt(rng.Next(versions.Count));
                    }
                    var (oldMap, oldValues) = versions[rng.Next(versions.Count)];
                    for (int j = 0; j < oldValues.Length; j++)
                    {
                        Check.That(oldMap.TryGetValue(j, out string? text) ? text == oldValues[j].ToString() : oldValues[j] == 0, "an old version of a map changed");
                    }
                }
            }
        });
    }
}
