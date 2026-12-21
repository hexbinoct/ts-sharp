// Ported from TypeScript v7.1.2: tsc/internal/tspath/doc.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.

namespace TsSharp.TsPath;

/// <summary>
/// Package-level functions and constants of Go package <c>tspath</c>, which defines rooted path types and
/// canonical path keys:
/// <code>
///                        RootedFilePath
///                       /
/// string --> RootedPath
///                       \
///                        RootedDirectoryPath
///
/// RootedPath + CaseSensitivity --> PathKey
/// </code>
/// Rooted paths preserve their normalized path text and casing. RootedFilePath
/// and RootedDirectoryPath express intended use; they do not assert filesystem
/// existence or kind. Use CaseSensitivity.PathKey to derive a PathKey for
/// comparison and lookup. Do not use a PathKey as a rooted path.
/// <para>
/// Use constructors to resolve, normalize, or validate strings. Converting a
/// RootedFilePath or RootedDirectoryPath to RootedPath is lossless. Choosing
/// file or directory intent for a RootedPath is explicit.
/// </para>
/// <para>
/// Use ToRootedPath, ToRootedFilePath, or ToRootedDirectoryPath for a path that
/// may be relative and needs resolution against a current directory. Use a
/// FromNormalized constructor only when the input is already rooted and
/// normalized. Derive a PathKey only when a canonical key is needed for a
/// comparison, set, or map lookup.
/// </para>
/// <para>
/// RootedFilePath.RemoveFileExtension and RemoveExtension return FileNameStem
/// because removing an extension can break path normalization. Append the final
/// suffix before treating a stem as a rooted file path.
/// </para>
/// <para>
/// C# port notes: the Go string types are zero-cost readonly structs (see the design note in RootedPath.cs);
/// methods of Go's <c>CaseSensitivity</c> are extension members in <see cref="CaseSensitivityExtensions"/>;
/// Go panics are <see cref="System.InvalidOperationException"/>; Go multiple results are value tuples.
/// </para>
/// </summary>
public static partial class TsPathUtil
{
}
