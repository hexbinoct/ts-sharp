// C#-only adapters for part F (checker.go 31571-33352); no Go counterpart.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable

namespace TsSharp.Checking;

// Go: *ObjectLiteralDiscriminator satisfies the Discriminator interface implicitly through its unexported methods. The
// declared C# methods are internal (manifest contract), so the interface is implemented explicitly here.
public sealed partial class ObjectLiteralDiscriminator : Discriminator
{
    int Discriminator.len() => len();

    string Discriminator.name(int index) => name(index);

    bool Discriminator.matches(int index, Type t) => matches(index, t);
}

// Go: *Checker satisfies modulespecifiers.CheckerShape implicitly (GetSymbolAtLocation, GetAliasedSymbol, both in
// checker.go part F). The node builder passes the checker to ModuleSpecifiersUtil.GetModuleSpecifiers, so the interface
// is declared here; the public methods implement it implicitly.
public sealed partial class Checker : TsSharp.ModuleSpecifiers.CheckerShape
{
}
