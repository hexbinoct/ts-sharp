// Port of Go's standard testing/fstest.MapFS (go1.27: testing/fstest/mapfs.go), which vfstest is built on.
// Only the parts vfstest uses are ported (Open with symlink resolution, file and directory handles).
// Copyright 2020 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style license.
using System;
using System.Collections.Generic;

namespace TsSharp.Vfs.VfsTest;

/// <summary>Go: <c>fstest.MapFile</c> — a single file in a <see cref="FsTestMapFS"/>. Go copies it by value
/// (<c>fCopy := *f</c>); use <see cref="Clone"/> for that.</summary>
public sealed class MapFile
{
    /// <summary>File content or symlink destination.</summary>
    public byte[] Data = [];

    public FileMode Mode;

    public DateTime ModTime;

    public object? Sys;

    public MapFile Clone() => (MapFile)MemberwiseClone();
}

/// <summary>
/// Go: <c>fstest.MapFS</c> — an in-memory file system represented as a map from path names (arguments to Open)
/// to information about the files, directories, or symbolic links they represent. Parent directories that are not
/// in the map are synthesized. Opening or reading a directory iterates over the entire map.
/// </summary>
public sealed class FsTestMapFS : IGoFS
{
    internal readonly Dictionary<string, MapFile> Files;

    public FsTestMapFS(int capacity = 0) => Files = new Dictionary<string, MapFile>(capacity);

    public MapFile? this[string name]
    {
        get => Files.GetValueOrDefault(name);
        set
        {
            if (value is null) Files.Remove(name);
            else Files[name] = value;
        }
    }

    public int Count => Files.Count;

    /// <summary>Go: <c>MapFS.Open</c> — opens the named file after following any symbolic links.</summary>
    public (IGoFile? file, Exception? err) Open(string name)
    {
        if (!GoFsUtil.ValidPath(name)) return (null, new PathError("open", name, GoFsUtil.ErrNotExist));
        (string realName, bool ok) = ResolveSymlinks(name);
        if (!ok) return (null, new PathError("open", name, GoFsUtil.ErrNotExist));

        MapFile? file = Files.GetValueOrDefault(realName);
        if (file is not null && (file.Mode & FileMode.ModeDir) == 0)
        {
            // Ordinary file
            return (new OpenMapFile(name, new MapFileInfo(GoPath.Base(name), file)), null);
        }

        // Directory, possibly synthesized.
        // Note that file can be null here: the map need not contain explicit parent directories for all its files.
        // But file can also be non-null, in case the user wants to set metadata for the directory explicitly.
        // Either way, we need to construct the list of children of this directory.
        List<MapFileInfo>? list = null;
        var need = new HashSet<string>();
        if (realName == ".")
        {
            foreach ((string fname, MapFile f) in Files)
            {
                int i = fname.IndexOf('/');
                if (i < 0)
                {
                    if (fname != ".") (list ??= []).Add(new MapFileInfo(fname, f));
                }
                else
                {
                    need.Add(fname[..i]);
                }
            }
        }
        else
        {
            string prefix = realName + "/";
            foreach ((string fname, MapFile f) in Files)
            {
                if (fname.StartsWith(prefix, StringComparison.Ordinal))
                {
                    ReadOnlySpan<char> felem = fname.AsSpan(prefix.Length);
                    int i = felem.IndexOf('/');
                    if (i < 0) (list ??= []).Add(new MapFileInfo(new string(felem), f));
                    else need.Add(fname.Substring(prefix.Length, i));
                }
            }
            // If the directory name is not in the map,
            // and there are no children of the name in the map,
            // then the directory is treated as not existing.
            if (file is null && list is null && need.Count == 0)
            {
                return (null, new PathError("open", name, GoFsUtil.ErrNotExist));
            }
        }
        list ??= [];
        foreach (MapFileInfo fi in list) need.Remove(fi.RawName);
        foreach (string n in need) list.Add(new MapFileInfo(n, new MapFile { Mode = FileMode.ModeDir | (FileMode)0x16D })); // 0o555
        Core.GoSort.SortFunc(list, static (a, b) => Core.StringUtil.CompareCodePoints(a.RawName, b.RawName));

        file ??= new MapFile { Mode = FileMode.ModeDir | (FileMode)0x16D };
        string elem = name == "." ? "." : name[(name.LastIndexOf('/') + 1)..];
        return (new MapDir(name, new MapFileInfo(elem, file), list.ToArray()), null);
    }

    /// <summary>Go: <c>MapFS.resolveSymlinks</c>.</summary>
    private (string name, bool ok) ResolveSymlinks(string name)
    {
        // Fast path: if a symlink is in the map, resolve it.
        if (Files.TryGetValue(name, out MapFile? file) && file.Mode.Type() == FileMode.ModeSymlink)
        {
            string target = System.Text.Encoding.UTF8.GetString(file.Data);
            if (GoPath.IsAbs(target)) return ("", false);
            return ResolveSymlinks(GoPath.Join(GoPath.Dir(name), target));
        }

        // Check if each parent directory (starting at root) is a symlink.
        for (int i = 0; i < name.Length;)
        {
            int j = name.AsSpan(i).IndexOf('/');
            string dir;
            if (j < 0)
            {
                dir = name;
                i = name.Length;
            }
            else
            {
                dir = name[..(i + j)];
                i += j;
            }
            if (Files.TryGetValue(dir, out MapFile? f) && f.Mode.Type() == FileMode.ModeSymlink)
            {
                string target = System.Text.Encoding.UTF8.GetString(f.Data);
                if (GoPath.IsAbs(target)) return ("", false);
                return ResolveSymlinks(GoPath.Join(GoPath.Dir(dir), target) + name[i..]);
            }
            i += 1; // len("/")
        }
        return (name, GoFsUtil.ValidPath(name));
    }

    /// <summary>Go: <c>fstest.mapFileInfo</c> — implements FileInfo and DirEntry for a given map file.</summary>
    internal sealed class MapFileInfo(string name, MapFile f) : IFileInfo, IDirEntry
    {
        internal string RawName => name;

        internal MapFile File => f;

        public string Name => GoPath.Base(name);

        public long Size => f.Data.Length;

        public FileMode Mode => f.Mode;

        public FileMode Type => f.Mode.Type();

        public DateTime ModTime => f.ModTime;

        public bool IsDir => (f.Mode & FileMode.ModeDir) != 0;

        public object? Sys => f.Sys;

        public (IFileInfo? info, Exception? err) Info() => (this, null);

        public override string ToString() => GoFsUtil.FormatFileInfo(this);
    }

    /// <summary>Go: <c>fstest.openMapFile</c> — a regular (non-directory) file open for reading.</summary>
    internal sealed class OpenMapFile(string path, MapFileInfo info) : IGoFile
    {
        internal string Path => path;

        public (IFileInfo? info, Exception? err) Stat() => (info, null);

        public (T value, Exception? err) ReadAll<T>(ReadOnlySpanFunc<byte, T> consume) => (consume(info.File.Data), null);
    }

    /// <summary>Go: <c>fstest.mapDir</c> — a directory open for reading.</summary>
    internal sealed class MapDir(string path, MapFileInfo info, MapFileInfo[] entry) : IReadDirFile
    {
        private int _offset;

        public (IFileInfo? info, Exception? err) Stat() => (info, null);

        public (T value, Exception? err) ReadAll<T>(ReadOnlySpanFunc<byte, T> consume) =>
            (default!, new PathError("read", path, GoFsUtil.ErrInvalid));

        public (IDirEntry[]? entries, Exception? err) ReadDir(int count)
        {
            int n = entry.Length - _offset;
            if (n == 0 && count > 0) return (null, GoFsUtil.NewError("EOF"));
            if (count > 0 && n > count) n = count;
            var list = new IDirEntry[n];
            for (int i = 0; i < list.Length; i++) list[i] = entry[_offset + i];
            _offset += n;
            return (list, null);
        }
    }
}
