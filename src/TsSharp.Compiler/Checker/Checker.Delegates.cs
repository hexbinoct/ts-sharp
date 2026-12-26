// C#-only performance helpers (no Go counterpart): cached delegates for instance methods used as callbacks.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    // Converting an instance method group to a delegate allocates a new delegate every time (a Go method value
    // passed as an argument does not escape). The call sites below pass these cached delegates instead, so the
    // conversion happens once per checker; they are the same methods, so behavior is unchanged.
    private Func<Type, Type, Ternary> _compareTypesIdenticalFunc;
    private Func<Type, Type, Ternary> _compareTypesSubtypeOfFunc;
    private TypeComparer _compareTypesAssignableFunc;
    private Func<Symbol, Type> _getNonMissingTypeOfSymbolFunc;
    private Comparison<Symbol> _compareSymbolsComparison;
    private Func<Node, bool> _isContextSensitiveReturnStatementFunc;

    internal Func<Type, Type, Ternary> compareTypesIdenticalFunc => _compareTypesIdenticalFunc ??= compareTypesIdentical;
    internal Func<Type, Type, Ternary> compareTypesSubtypeOfFunc => _compareTypesSubtypeOfFunc ??= compareTypesSubtypeOf;
    internal TypeComparer compareTypesAssignableFunc => _compareTypesAssignableFunc ??= compareTypesAssignable;
    internal Func<Symbol, Type> getNonMissingTypeOfSymbolFunc => _getNonMissingTypeOfSymbolFunc ??= getNonMissingTypeOfSymbol;
    internal Comparison<Symbol> compareSymbolsComparison => _compareSymbolsComparison ??= new Comparison<Symbol>(compareSymbols);

    // The return-statement visitor of hasContextSensitiveReturnExpression (it captures only the checker).
    internal Func<Node, bool> isContextSensitiveReturnStatementFunc => _isContextSensitiveReturnStatementFunc ??=
        statement => statement.Expression() != null && isContextSensitive(statement.Expression());
}
