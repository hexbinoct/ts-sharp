namespace TsSharp.Core;
static class BufferPool
{
    public static byte[] RentUtf8(string s, out int length) { var b = System.Text.Encoding.UTF8.GetBytes(s); length = b.Length; return b; }
    public static void Return(byte[] b) { }
}
static class Debug { public static void Assert(bool c) { } }
static class BufferPool<T>
{
    public const int MaxPooledLength = 1 << 20;
    public static T[] Rent(int n) => new T[n];
    public static void Return(T[] a) { }
}
