// C#-only adapters for part E (relater.go); no Go counterpart.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable

namespace TsSharp.Checking;

// Go: *TypeDiscriminator satisfies the Discriminator interface implicitly through its unexported methods. The
// declared C# methods are internal (manifest contract), so the interface is implemented explicitly here.
public sealed partial class TypeDiscriminator : Discriminator
{
    int Discriminator.len() => len();

    string Discriminator.name(int index) => name(index);

    bool Discriminator.matches(int index, Type t) => matches(index, t);
}
