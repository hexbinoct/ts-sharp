// Ported from TypeScript v7.1.2: tsc/internal/project/ata/validatepackagename.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;

namespace TsSharp.Projects.Ata;

public enum NameValidationResult
{
    NameOk,
    EmptyName,
    NameTooLong,
    NameStartsWithDot,
    NameStartsWithUnderscore,
    NameContainsNonURISafeCharacters,
}

public static partial class AtaUtil
{
    private const int maxPackageNameLength = 214;

    /// <summary>Validates package name using rules defined at https://docs.npmjs.com/files/package.json</summary>
    public static (NameValidationResult result, string name, bool isScopeName) ValidatePackageName(string packageName) =>
        validatePackageNameWorker(packageName, supportScopedPackage: true);

    private static (NameValidationResult result, string name, bool isScopeName) validatePackageNameWorker(string packageName, bool supportScopedPackage)
    {
        if (packageName.Length == 0) return (NameValidationResult.EmptyName, "", false);
        if (Encoding.UTF8.GetByteCount(packageName) > maxPackageNameLength) return (NameValidationResult.NameTooLong, "", false);
        if (packageName[0] == '.') return (NameValidationResult.NameStartsWithDot, "", false);
        if (packageName[0] == '_') return (NameValidationResult.NameStartsWithUnderscore, "", false);
        // check if name is scope package like: starts with @ and has one '/' in the middle
        // scoped packages are not currently supported
        if (supportScopedPackage && packageName[0] == '@')
        {
            int slash = packageName.IndexOf('/');
            if (slash > 1 && slash < packageName.Length - 1 && packageName.IndexOf('/', slash + 1) < 0)
            {
                string scope = packageName[1..slash];
                string scopedPackageName = packageName[(slash + 1)..];
                var (scopeResult, _, _) = validatePackageNameWorker(scope, supportScopedPackage: false);
                if (scopeResult != NameValidationResult.NameOk) return (scopeResult, scope, true);
                var (packageResult, _, _) = validatePackageNameWorker(scopedPackageName, supportScopedPackage: false);
                if (packageResult != NameValidationResult.NameOk) return (packageResult, scopedPackageName, false);
                return (NameValidationResult.NameOk, "", false);
            }
        }
        // Go: url.QueryEscape(packageName) != packageName
        foreach (char c in packageName)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '~')) return (NameValidationResult.NameContainsNonURISafeCharacters, "", false);
        }
        return (NameValidationResult.NameOk, "", false);
    }

    internal static string RenderPackageNameValidationFailure(string typing, NameValidationResult result, string name, bool isScopeName)
    {
        string kind = isScopeName ? "Scope" : "Package";
        if (name == "") name = typing;
        return result switch
        {
            NameValidationResult.EmptyName => $"'{typing}':: {kind} name '{name}' cannot be empty",
            NameValidationResult.NameTooLong => $"'{typing}':: {kind} name '{name}' should be less than {maxPackageNameLength} characters",
            NameValidationResult.NameStartsWithDot => $"'{typing}':: {kind} name '{name}' cannot start with '.'",
            NameValidationResult.NameStartsWithUnderscore => $"'{typing}':: {kind} name '{name}' cannot start with '_'",
            NameValidationResult.NameContainsNonURISafeCharacters => $"'{typing}':: {kind} name '{name}' contains non URI safe characters",
            NameValidationResult.NameOk => throw new InvalidOperationException("Unexpected Ok result"),
            _ => throw new InvalidOperationException("Unknown package name validation result"),
        };
    }
}
