// C#-only declarations for part C's EmitResolver.cs (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable

namespace TsSharp.Checking;

// Go: var _ printer.EmitResolver = (*EmitResolver)(nil). Go satisfies the interface implicitly; every member it needs
// is public in EmitResolver.cs, so C# implements it implicitly too.
public sealed partial class EmitResolver : TsSharp.Printing.EmitResolver
{
}
