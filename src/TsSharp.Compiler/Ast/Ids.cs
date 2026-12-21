// Ported from TypeScript v7.1.2: tsc/internal/ast/ids.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go: type NodeId uint64; type SymbolId uint64. C# has no named integer types, so these are project-wide aliases
// of ulong (block-allocated ids start at BlockIdOffset = 2^48, so the Go width is required).
global using NodeId = System.UInt64;
global using SymbolId = System.UInt64;
