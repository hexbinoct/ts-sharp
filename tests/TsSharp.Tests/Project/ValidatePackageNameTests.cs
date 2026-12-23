// Ported from TypeScript v7.1.2: tsc/internal/project/ata/validatepackagename_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Projects.Ata;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.IoVfs;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Localization;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Dirty = TsSharp.Projects.Dirty;
using static TsSharp.Tests.Projects.GoTest;
using Diagnostic = TsSharp.Ast.Diagnostic;
using LspDiagnostic = TsSharp.Lsp.LsProto.Diagnostic;
using Program = TsSharp.Compiling.Program;
using Project = TsSharp.Projects.Project;
using SessionInit = TsSharp.Projects.SessionInit;
using Snapshot = TsSharp.Projects.Snapshot;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Tests.Projects;

public sealed class ValidatePackageNameTests
{
    [Fact]
    public void NameCannotBeTooLong()
    {
        var packageName = new System.Text.StringBuilder();
        packageName.Append("a");
        for (int i = 0; i < 8; i++)
        {
            packageName.Append(packageName.ToString());
        }
        var (status, _, _) = AtaUtil.ValidatePackageName(packageName.ToString());
        Assert.Equal(NameValidationResult.NameTooLong, status);
    }

    [Fact]
    public void PackageNameCannotStartWithDot()
    {
        var (status, _, _) = AtaUtil.ValidatePackageName(".foo");
        Assert.Equal(NameValidationResult.NameStartsWithDot, status);
    }

    [Fact]
    public void PackageNameCannotStartWithUnderscore()
    {
        var (status, _, _) = AtaUtil.ValidatePackageName("_foo");
        Assert.Equal(NameValidationResult.NameStartsWithUnderscore, status);
    }

    [Fact]
    public void PackageNonURISafeCharactersAreNotSupported()
    {
        var (status, _, _) = AtaUtil.ValidatePackageName("  scope  ");
        Assert.Equal(NameValidationResult.NameContainsNonURISafeCharacters, status);
        (status, _, _) = AtaUtil.ValidatePackageName("; say ‘Hello from TypeScript!’ #");
        Assert.Equal(NameValidationResult.NameContainsNonURISafeCharacters, status);
        (status, _, _) = AtaUtil.ValidatePackageName("a/b/c");
        Assert.Equal(NameValidationResult.NameContainsNonURISafeCharacters, status);
    }

    [Fact]
    public void ScopedPackageNameIsSupported()
    {
        var (status, _, _) = AtaUtil.ValidatePackageName("@scope/bar");
        Assert.Equal(NameValidationResult.NameOk, status);
    }

    [Fact]
    public void ScopedNameInScopedPackageNameCannotStartWithDot()
    {
        var (status, name, isScopeName) = AtaUtil.ValidatePackageName("@.scope/bar");
        Assert.Equal(NameValidationResult.NameStartsWithDot, status);
        Assert.Equal(".scope", name);
        Assert.True(isScopeName);
        (status, name, isScopeName) = AtaUtil.ValidatePackageName("@.scope/.bar");
        Assert.Equal(NameValidationResult.NameStartsWithDot, status);
        Assert.Equal(".scope", name);
        Assert.True(isScopeName);
    }

    [Fact]
    public void ScopedNameInScopedPackageNameCannotStartWithUnderscore()
    {
        var (status, name, isScopeName) = AtaUtil.ValidatePackageName("@_scope/bar");
        Assert.Equal(NameValidationResult.NameStartsWithUnderscore, status);
        Assert.Equal("_scope", name);
        Assert.True(isScopeName);
        (status, name, isScopeName) = AtaUtil.ValidatePackageName("@_scope/_bar");
        Assert.Equal(NameValidationResult.NameStartsWithUnderscore, status);
        Assert.Equal("_scope", name);
        Assert.True(isScopeName);
    }

    [Fact]
    public void ScopeNameInScopedPackageNameWithNonURISafeCharactersAreNotSupported()
    {
        var (status, name, isScopeName) = AtaUtil.ValidatePackageName("@  scope  /bar");
        Assert.Equal(NameValidationResult.NameContainsNonURISafeCharacters, status);
        Assert.Equal("  scope  ", name);
        Assert.True(isScopeName);
        (status, name, isScopeName) = AtaUtil.ValidatePackageName("@; say ‘Hello from TypeScript!’ #/bar");
        Assert.Equal(NameValidationResult.NameContainsNonURISafeCharacters, status);
        Assert.Equal("; say ‘Hello from TypeScript!’ #", name);
        Assert.True(isScopeName);
        (status, name, isScopeName) = AtaUtil.ValidatePackageName("@  scope  /  bar  ");
        Assert.Equal(NameValidationResult.NameContainsNonURISafeCharacters, status);
        Assert.Equal("  scope  ", name);
        Assert.True(isScopeName);
    }

    [Fact]
    public void PackageNameInScopedPackageNameCannotStartWithDot()
    {
        var (status, name, isScopeName) = AtaUtil.ValidatePackageName("@scope/.bar");
        Assert.Equal(NameValidationResult.NameStartsWithDot, status);
        Assert.Equal(".bar", name);
        Assert.False(isScopeName);
    }

    [Fact]
    public void PackageNameInScopedPackageNameCannotStartWithUnderscore()
    {
        var (status, name, isScopeName) = AtaUtil.ValidatePackageName("@scope/_bar");
        Assert.Equal(NameValidationResult.NameStartsWithUnderscore, status);
        Assert.Equal("_bar", name);
        Assert.False(isScopeName);
    }

    [Fact]
    public void PackageNameInScopedPackageNameWithNonURISafeCharactersAreNotSupported()
    {
        var (status, name, isScopeName) = AtaUtil.ValidatePackageName("@scope/  bar  ");
        Assert.Equal(NameValidationResult.NameContainsNonURISafeCharacters, status);
        Assert.Equal("  bar  ", name);
        Assert.False(isScopeName);
        (status, name, isScopeName) = AtaUtil.ValidatePackageName("@scope/; say ‘Hello from TypeScript!’ #");
        Assert.Equal(NameValidationResult.NameContainsNonURISafeCharacters, status);
        Assert.Equal("; say ‘Hello from TypeScript!’ #", name);
        Assert.False(isScopeName);
    }

}
