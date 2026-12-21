// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmock/wrapper.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
namespace TsSharp.Vfs.VfsMock;

public static class VfsMockUtil
{
    /// <summary>Wrap wraps an <see cref="IFS"/> and returns a <see cref="FSMock"/> which calls it.</summary>
    public static FSMock Wrap(IFS fs) => new()
    {
        DirectoryExistsFunc = fs.DirectoryExists,
        FileExistsFunc = fs.FileExists,
        GetAccessibleEntriesFunc = fs.GetAccessibleEntries,
        ReadFileFunc = fs.ReadFile,
        RealpathFunc = fs.Realpath,
        RemoveFunc = fs.Remove,
        ChtimesFunc = fs.Chtimes,
        StatFunc = fs.Stat,
        CaseSensitivityFunc = fs.CaseSensitivity,
        WriteFileFunc = fs.WriteFile,
        AppendFileFunc = fs.AppendFile,
    };
}
