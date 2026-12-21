// SHIM (printer lane): ports of the tsc/internal/ast/utilities.go functions the printer needs (TypeScript v7.1.2).
// Owner: the ast/utilities.go+astnav lane — delete each member once the real AstUtil member lands on main.
// All members previously here (NodeIsSynthesized, RangeIsSynthesized, PositionIsSynthesized, IsMemberName,
// IsPrologueDirective, IsParseTreeNode, TryGetPropertyNameOfBindingOrAssignmentElement,
// GetTargetOfBindingOrAssignmentElement, NodeIsMissing, NodeIsPresent, IsTypeNodeKind, IsTypeNode) landed on main
// with ast/utilities.go and were removed when main was merged into the printer lane.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable

namespace TsSharp.Ast;

public static partial class AstUtil
{
}
