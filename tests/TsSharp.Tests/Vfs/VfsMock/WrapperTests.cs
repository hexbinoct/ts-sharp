// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmock/wrapper_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using System.Reflection;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsMock;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Vfs.VfsMockTests;

public class WrapperTests
{
    [Fact]
    public void TestWrap()
    {
        FSMock wrapper = VfsMockUtil.Wrap(VfsTestUtil.FromMap(new Dictionary<string, string>(), CaseSensitivity.CaseSensitive));

        int checkedFields = 0;
        foreach (FieldInfo field in typeof(FSMock).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert.True(field.GetValue(wrapper) is not null, $"field {field.Name} should not be zero; update Wrap");
            checkedFields++;
        }
        Assert.Equal(11, checkedFields);
    }
}
