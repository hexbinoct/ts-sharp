// Garbage of known shapes. What counting frees of each class is written next to it; check.py compares.
using System;
using System.Runtime.CompilerServices;

const int N = 1000;
object[] alive = Shapes.Alive(N);
Shapes.Make(N);
Shapes.Overwrite();
GC.Collect();
GC.KeepAlive(alive);

class ListNode { public ListNode Next; }                              // freed: a list of 100
class PairNode { public PairNode Other; }                             // held: two that refer to each other
class SelfNode { public SelfNode Self; }                              // held
class TailNode { public object Next; }                                // held: a cycle refers to a list of 10
class TailCycle { public TailCycle Other; public TailNode Tail; }     // held
class FrontNode { public object Next; }                               // freed: a list of 10 that refers to a cycle
class FrontCycle { public FrontCycle Other; }                         // held
class TreeNode { public TreeNode Parent, Left, Right; }               // held, but freed if Parent is not counted: 15 in a tree
struct Entry { public int Key; public object Value; }
class TableOwner { public Entry[] Entries; }                          // held: an array of structs refers back to the owner
class TableValue { public TableOwner Owner; }                         // held
class LiveNode { public LiveNode Next; public LiveNode Parent; }      // alive

static class Shapes
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object[] Alive(int n)
    {
        var result = new object[n];
        for (int i = 0; i < n; i++) { var a = new LiveNode(); a.Next = new LiveNode { Parent = a }; result[i] = a; }
        return result;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Make(int n)
    {
        for (int i = 0; i < n; i++)
        {
            ListNode list = null;
            for (int k = 0; k < 100; k++) list = new ListNode { Next = list };
            var pair = new PairNode();
            pair.Other = new PairNode { Other = pair };
            var self = new SelfNode();
            self.Self = self;
            TailNode tail = null;
            for (int k = 0; k < 10; k++) tail = new TailNode { Next = tail };
            var cycle = new TailCycle { Tail = tail };
            cycle.Other = new TailCycle { Other = cycle };
            var second = new FrontCycle();
            second.Other = new FrontCycle { Other = second };
            object front = second;
            for (int k = 0; k < 10; k++) front = new FrontNode { Next = front };
            Tree(null, 4);
            var owner = new TableOwner { Entries = new Entry[4] };
            owner.Entries[2].Value = new TableValue { Owner = owner };
        }
    }

    static TreeNode Tree(TreeNode parent, int depth)
    {
        if (depth == 0) return null;
        var node = new TreeNode { Parent = parent };
        node.Left = Tree(node, depth - 1);
        node.Right = Tree(node, depth - 1);
        return node;
    }

    /// The stack may still hold some references.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Overwrite() { Span<long> s = stackalloc long[4000]; s.Fill(1); GC.KeepAlive(s.Length); }
}
