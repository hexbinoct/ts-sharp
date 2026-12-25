// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 4604-7562: member overrides, index
// constraints, property initialization, interfaces, enums, modules, imports and exports, variable declarations,
// decorators, iteration types, aliases, type aliases, merged declarations, unused identifiers)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal Type getTypeWithoutSignatures(Type t)
    {
        if ((t.flags & TypeFlags.Object) != 0)
        {
            var resolved = resolveStructuredTypeMembers(t);
            if (len(resolved.getSignatures()) != 0)
            {
                var result = newObjectType(ObjectFlags.Anonymous, t.symbol);
                result.objectFlags |= ObjectFlags.MembersResolved;
                result.AsObjectType().members = resolved.getMembers();
                result.AsObjectType().properties = resolved.getProperties();
                return result;
            }
        }
        else if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return getIntersectionType(CoreUtil.Map(t.AsIntersectionType().types, getTypeWithoutSignatures));
        }
        return t;
    }

    internal void checkKindsOfPropertyMemberOverrides(Type t, Type baseType)
    {
        // TypeScript 1.0 spec (April 2014): 8.2.3
        // A derived class inherits all members from its base class it doesn't override.
        // Inheritance means that a derived class implicitly contains all non - overridden members of the base class.
        // Both public and private property members are inherited, but only public property members can be overridden.
        // A property member in a derived class is said to override a property member in a base class
        // when the derived class property member has the same name and kind(instance or static)
        // as the base class property member.
        // The type of an overriding property member must be assignable(section 3.8.4)
        // to the type of the overridden property member, or otherwise a compile - time error occurs.
        // Base class instance member functions can be overridden by derived class instance member functions,
        // but not by other kinds of members.
        // Base class instance member variables and accessors can be overridden by
        // derived class instance member variables and accessors, but not by other kinds of members.
        // NOTE: assignability is checked in checkClassDeclaration
        // Go: map[*ast.Node]MemberInfo; the key can be nil (no derived class declaration), so this is an
        // insertion-ordered list of entries searched linearly.
        List<checkKindsOfPropertyMemberOverrides_MemberInfo> notImplementedInfo = null;
        foreach (var baseProperty in getPropertiesOfType(baseType) ?? [])
        {
            var @base = getTargetSymbol(baseProperty);
            if ((@base.Flags() & SymbolFlags.Prototype) != 0)
            {
                continue;
            }
            var baseSymbol = getPropertyOfObjectType(t, @base.Name());
            if (baseSymbol == null)
            {
                continue;
            }
            var derived = getTargetSymbol(baseSymbol);
            var baseDeclarationFlags = getDeclarationModifierFlagsFromSymbol(@base);
            // In order to resolve whether the inherited method was overridden in the base class or not,
            // we compare the Symbols obtained. Since getTargetSymbol returns the symbol on the *uninstantiated*
            // type declaration, derived and base resolve to the same symbol even in the case of generic classes.
            if (derived == @base)
            {
                // derived class inherits base without override/redeclaration.
                if ((baseDeclarationFlags & ModifierFlags.Abstract) != 0)
                {
                    // It is an error to inherit an abstract member without implementing it or being declared abstract.
                    // If there is no declaration for the derived class (as in the case of class expressions),
                    // then the class cannot be declared abstract.
                    var derivedClassDecl = AstUtil.GetClassLikeDeclarationOfSymbol(t.symbol);
                    if (derivedClassDecl == null || !AstUtil.HasSyntacticModifier(derivedClassDecl, ModifierFlags.Abstract))
                    {
                        // Searches other base types for a declaration that would satisfy the inherited abstract member.
                        // (The class may have more than one base type via declaration merging with an interface with the
                        // same name.)
                        var derivedElsewhere = false;
                        foreach (var otherBaseType in getBaseTypes(t) ?? [])
                        {
                            if (otherBaseType == baseType)
                            {
                                continue;
                            }
                            var otherBaseSymbol = getPropertyOfObjectType(otherBaseType, @base.Name());
                            if (otherBaseSymbol != null && @base != getTargetSymbol(otherBaseSymbol))
                            {
                                // Derived property exists elsewhere.
                                derivedElsewhere = true;
                                break;
                            }
                        }
                        if (derivedElsewhere)
                        {
                            continue; // Go: continue basePropertyCheck
                        }
                        var baseTypeName = TypeToString(baseType);
                        var typeName = TypeToString(t);
                        notImplementedInfo ??= new();
                        var index = notImplementedInfo.FindIndex(e => e.errorNode == derivedClassDecl);
                        var missedProperties = index >= 0 ? notImplementedInfo[index].missedProperties : new List<string>();
                        missedProperties.Add(symbolToString(baseProperty));
                        var info = new checkKindsOfPropertyMemberOverrides_MemberInfo(derivedClassDecl, missedProperties, baseTypeName, typeName);
                        if (index >= 0)
                        {
                            notImplementedInfo[index] = info;
                        }
                        else
                        {
                            notImplementedInfo.Add(info);
                        }
                    }
                }
            }
            else
            {
                // derived overrides base.
                var derivedDeclarationFlags = getDeclarationModifierFlagsFromSymbol(derived);
                if ((baseDeclarationFlags & ModifierFlags.Private) != 0 || (derivedDeclarationFlags & ModifierFlags.Private) != 0)
                {
                    // either base or derived property is private - not override, skip it
                    continue;
                }
                Message errorMessage;
                var basePropertyFlags = @base.Flags() & SymbolFlags.PropertyOrAccessor;
                var derivedPropertyFlags = derived.Flags() & SymbolFlags.PropertyOrAccessor;
                if (basePropertyFlags != 0 && derivedPropertyFlags != 0)
                {
                    // property/accessor is overridden with property/accessor
                    if ((@base.CheckFlags() & CheckFlags.Mapped) != 0 ||
                        derived.ValueDeclaration() != null && AstUtil.IsBinaryExpression(derived.ValueDeclaration()) ||
                        arePropertiesAbstractOrInterface(@base, baseDeclarationFlags))
                    {
                        // when the base property is abstract or from an interface, base/derived flags don't need to match
                        // for intersection properties, this must be true of *any* of the declarations, for others it must be true of *all*
                        // same when the derived property is from an assignment
                        continue;
                    }
                    var overriddenInstanceProperty = basePropertyFlags != SymbolFlags.Property && derivedPropertyFlags == SymbolFlags.Property;
                    var overriddenInstanceAccessor = basePropertyFlags == SymbolFlags.Property && derivedPropertyFlags != SymbolFlags.Property;
                    if (overriddenInstanceProperty || overriddenInstanceAccessor)
                    {
                        var overrideMessage = CoreUtil.IfElse(overriddenInstanceProperty,
                            Diagnostics.X_0_is_defined_as_an_accessor_in_class_1_but_is_overridden_here_in_2_as_an_instance_property,
                            Diagnostics.X_0_is_defined_as_a_property_in_class_1_but_is_overridden_here_in_2_as_an_accessor);
                        error(CoreUtil.OrElse(AstUtil.GetNameOfDeclaration(derived.ValueDeclaration()), derived.ValueDeclaration()), overrideMessage, symbolToString(@base), TypeToString(baseType), TypeToString(t));
                    }
                    else if (compilerOptions.GetUseDefineForClassFields())
                    {
                        var uninitialized = CoreUtil.Find(derived.Declarations(), d => AstUtil.IsPropertyDeclaration(d) && d.Initializer() == null);
                        if (uninitialized != null && (derived.Flags() & SymbolFlags.Transient) == 0 && (baseDeclarationFlags & ModifierFlags.Abstract) == 0 && (derivedDeclarationFlags & ModifierFlags.Abstract) == 0 && !CoreUtil.Some(derived.Declarations(), d => (d.Flags & NodeFlags.Ambient) != 0))
                        {
                            var constructor = AstUtil.FindConstructorDeclaration(AstUtil.GetClassLikeDeclarationOfSymbol(t.symbol));
                            var propName = uninitialized.Name();
                            if (isExclamationToken(uninitialized.PostfixToken()) || constructor == null || !AstUtil.IsIdentifier(propName) || !strictNullChecks || !isPropertyInitializedInConstructor(propName, t, constructor))
                            {
                                var overwriteMessage = Diagnostics.Property_0_will_overwrite_the_base_property_in_1_If_this_is_intentional_add_an_initializer_Otherwise_add_a_declare_modifier_or_remove_the_redundant_declaration;
                                error(CoreUtil.OrElse(AstUtil.GetNameOfDeclaration(derived.ValueDeclaration()), derived.ValueDeclaration()), overwriteMessage, symbolToString(@base), TypeToString(baseType));
                            }
                        }
                    }
                    // correct case
                    continue;
                }
                else if (isPrototypeProperty(@base))
                {
                    if (isPrototypeProperty(derived) || (derived.Flags() & SymbolFlags.Property) != 0)
                    {
                        // method is overridden with method or property -- correct case
                        continue;
                    }
                    else
                    {
                        errorMessage = Diagnostics.Class_0_defines_instance_member_function_1_but_extended_class_2_defines_it_as_instance_member_accessor;
                    }
                }
                else if ((@base.Flags() & SymbolFlags.Accessor) != 0)
                {
                    errorMessage = Diagnostics.Class_0_defines_instance_member_accessor_1_but_extended_class_2_defines_it_as_instance_member_function;
                }
                else
                {
                    errorMessage = Diagnostics.Class_0_defines_instance_member_property_1_but_extended_class_2_defines_it_as_instance_member_function;
                }
                error(CoreUtil.OrElse(AstUtil.GetNameOfDeclaration(derived.ValueDeclaration()), derived.ValueDeclaration()), errorMessage, TypeToString(baseType), symbolToString(@base), TypeToString(t));
            }
        }
        if (notImplementedInfo != null)
        {
            foreach (var memberInfo in notImplementedInfo)
            {
                var errorNode = memberInfo.errorNode;
                if (memberInfo.missedProperties.Count == 1)
                {
                    var missedProperty = memberInfo.missedProperties[0];
                    if (AstUtil.IsClassExpression(errorNode))
                    {
                        error(errorNode, Diagnostics.Non_abstract_class_expression_does_not_implement_inherited_abstract_member_0_from_class_1, missedProperty, memberInfo.baseTypeName);
                    }
                    else
                    {
                        error(errorNode, Diagnostics.Non_abstract_class_0_does_not_implement_inherited_abstract_member_1_from_class_2, memberInfo.typeName, missedProperty, memberInfo.baseTypeName);
                    }
                }
                else if (memberInfo.missedProperties.Count > 5)
                {
                    var missedProperties = quotedAndCommaSeparated(memberInfo.missedProperties.GetRange(0, 4).ToArray());
                    var remainingMissedProperties = memberInfo.missedProperties.Count - 4;
                    if (AstUtil.IsClassExpression(errorNode))
                    {
                        error(errorNode, Diagnostics.Non_abstract_class_expression_is_missing_implementations_for_the_following_members_of_0_Colon_1_and_2_more, memberInfo.baseTypeName, missedProperties, remainingMissedProperties);
                    }
                    else
                    {
                        error(errorNode, Diagnostics.Non_abstract_class_0_is_missing_implementations_for_the_following_members_of_1_Colon_2_and_3_more, memberInfo.typeName, memberInfo.baseTypeName, missedProperties, remainingMissedProperties);
                    }
                }
                else
                {
                    var missedProperties = quotedAndCommaSeparated(memberInfo.missedProperties.ToArray());
                    if (AstUtil.IsClassExpression(errorNode))
                    {
                        error(errorNode, Diagnostics.Non_abstract_class_expression_is_missing_implementations_for_the_following_members_of_0_Colon_1, memberInfo.baseTypeName, missedProperties);
                    }
                    else
                    {
                        error(errorNode, Diagnostics.Non_abstract_class_0_is_missing_implementations_for_the_following_members_of_1_Colon_2, memberInfo.typeName, memberInfo.baseTypeName, missedProperties);
                    }
                }
            }
        }
    }

    // Go: the function-local `type MemberInfo struct` of checkKindsOfPropertyMemberOverrides (plus its map key).
    private readonly record struct checkKindsOfPropertyMemberOverrides_MemberInfo(Node errorNode, List<string> missedProperties, string baseTypeName, string typeName);

    internal bool arePropertiesAbstractOrInterface(Symbol @base, ModifierFlags baseDeclarationFlags)
    {
        if ((@base.CheckFlags() & CheckFlags.Synthetic) != 0)
        {
            return CoreUtil.Some(@base.Declarations(), d => isPropertyAbstractOrInterface(d, baseDeclarationFlags));
        }
        return CoreUtil.Every(@base.Declarations(), d => isPropertyAbstractOrInterface(d, baseDeclarationFlags));
    }

    internal bool isPropertyAbstractOrInterface(Node declaration, ModifierFlags baseDeclarationFlags) =>
        AstUtil.IsInterfaceDeclaration(declaration.Parent) ||
        (baseDeclarationFlags & ModifierFlags.Abstract) != 0 && (!AstUtil.IsPropertyDeclaration(declaration) || declaration.Initializer() == null);

    internal void checkMembersForOverrideModifier(Node node, Type t, Type typeWithThis, Type staticType)
    {
        Type baseWithThis = null;
        var baseTypeNode = AstUtil.GetClassExtendsHeritageElement(node);
        if (baseTypeNode != null)
        {
            var baseTypes = getBaseTypes(t);
            if (len(baseTypes) > 0)
            {
                baseWithThis = getTypeWithThisArgument(CoreUtil.FirstOrNil(baseTypes), t.AsInterfaceType().thisType, false);
            }
        }
        var baseStaticType = getBaseConstructorTypeOfClass(t);
        foreach (var member in node.Members() ?? [])
        {
            if (!AstUtil.HasAmbientModifier(member))
            {
                if (AstUtil.IsConstructorDeclaration(member))
                {
                    foreach (var param in member.Parameters() ?? [])
                    {
                        if (AstUtil.IsParameterPropertyDeclaration(param, member))
                        {
                            checkMemberForOverrideModifier(node, staticType, baseStaticType, baseWithThis, t, typeWithThis, param);
                        }
                    }
                }
                else
                {
                    checkMemberForOverrideModifier(node, staticType, baseStaticType, baseWithThis, t, typeWithThis, member);
                }
            }
        }
    }

    internal void checkMemberForOverrideModifier(Node node, Type staticType, Type baseStaticType, Type baseWithThis, Type t, Type typeWithThis, Node member)
    {
        var symbol = getSymbolOfDeclaration(member);
        if (symbol == null)
        {
            return;
        }

        checkMemberForOverrideModifierWorker(node, staticType, baseStaticType, baseWithThis, t, typeWithThis, hasOverrideModifier(member), AstUtil.HasAbstractModifier(member), AstUtil.IsStatic(member), AstUtil.IsParameterDeclaration(member), symbol, member);
    }

    internal MemberOverrideStatus getMemberOverrideModifierStatus(Node node, Node member, Symbol memberSymbol)
    {
        if (member.Name() == null || memberSymbol == null)
        {
            return MemberOverrideStatus.None;
        }

        var classSymbol = getSymbolOfDeclaration(node);
        if (classSymbol == null)
        {
            return MemberOverrideStatus.None;
        }

        var t = getDeclaredTypeOfSymbol(classSymbol);
        var typeWithThis = getTypeWithThisArgument(t, null, false);
        var staticType = getTypeOfSymbol(classSymbol);

        Type baseWithThis = null;
        if (AstUtil.GetClassExtendsHeritageElement(node) != null)
        {
            var baseTypes = getBaseTypes(t);
            if (len(baseTypes) > 0)
            {
                baseWithThis = getTypeWithThisArgument(baseTypes[0], t.AsInterfaceType().thisType, false);
            }
        }

        return checkMemberForOverrideModifierWorker(node, staticType, getBaseConstructorTypeOfClass(t), baseWithThis, t, typeWithThis, AstUtil.HasSyntacticModifier(member, ModifierFlags.Override), AstUtil.HasAbstractModifier(member), AstUtil.IsStatic(member), false /*memberIsParameterProperty*/, memberSymbol, null /*errorNode*/);
    }

    internal MemberOverrideStatus checkMemberForOverrideModifierWorker(Node node, Type staticType, Type baseStaticType, Type baseWithThis, Type t, Type typeWithThis, bool memberHasOverrideModifier, bool memberHasAbstractModifier, bool memberIsStatic, bool memberIsParameterProperty, Symbol member, Node errorNode)
    {
        var isJs = AstUtil.IsInJSFile(node);
        if (memberHasOverrideModifier && member.ValueDeclaration() != null && AstUtil.IsClassElement(member.ValueDeclaration()) && member.ValueDeclaration().Name() != null && isNonBindableDynamicName(member.ValueDeclaration().Name()))
        {
            if (errorNode != null)
            {
                error(errorNode, CoreUtil.IfElse(isJs, Diagnostics.This_member_cannot_have_a_JSDoc_comment_with_an_override_tag_because_its_name_is_dynamic, Diagnostics.This_member_cannot_have_an_override_modifier_because_its_name_is_dynamic));
            }
            return MemberOverrideStatus.HasInvalidOverride;
        }

        if (baseWithThis != null && (memberHasOverrideModifier || compilerOptions.NoImplicitOverride.IsTrue()))
        {
            var thisType = CoreUtil.IfElse(memberIsStatic, staticType, typeWithThis);
            var baseType = CoreUtil.IfElse(memberIsStatic, baseStaticType, baseWithThis);
            var prop = getPropertyOfType(thisType, member.Name());
            var baseProp = getPropertyOfType(baseType, member.Name());

            if (prop != null && baseProp == null && memberHasOverrideModifier)
            {
                if (errorNode != null)
                {
                    var suggestion = getSuggestedSymbolForNonexistentClassMember(AstUtil.SymbolName(member), baseType);
                    if (suggestion != null)
                    {
                        error(errorNode, CoreUtil.IfElse(isJs, Diagnostics.This_member_cannot_have_a_JSDoc_comment_with_an_override_tag_because_it_is_not_declared_in_the_base_class_0_Did_you_mean_1, Diagnostics.This_member_cannot_have_an_override_modifier_because_it_is_not_declared_in_the_base_class_0_Did_you_mean_1), TypeToString(baseWithThis), symbolToString(suggestion));
                    }
                    else
                    {
                        error(errorNode, CoreUtil.IfElse(isJs, Diagnostics.This_member_cannot_have_a_JSDoc_comment_with_an_override_tag_because_it_is_not_declared_in_the_base_class_0, Diagnostics.This_member_cannot_have_an_override_modifier_because_it_is_not_declared_in_the_base_class_0), TypeToString(baseWithThis));
                    }
                }
                return MemberOverrideStatus.HasInvalidOverride;
            }

            if (prop != null && baseProp != null && len(baseProp.Declarations()) > 0 && compilerOptions.NoImplicitOverride.IsTrue() && (node.Flags & NodeFlags.Ambient) == 0)
            {
                var baseHasAbstract = CoreUtil.Some(baseProp.Declarations(), AstUtil.HasAbstractModifier);
                if (memberHasOverrideModifier)
                {
                    return MemberOverrideStatus.None;
                }
                if (!baseHasAbstract)
                {
                    if (errorNode != null)
                    {
                        var message = CoreUtil.IfElse(memberIsParameterProperty,
                            CoreUtil.IfElse(isJs, Diagnostics.This_parameter_property_must_have_a_JSDoc_comment_with_an_override_tag_because_it_overrides_a_member_in_the_base_class_0, Diagnostics.This_parameter_property_must_have_an_override_modifier_because_it_overrides_a_member_in_base_class_0),
                            CoreUtil.IfElse(isJs, Diagnostics.This_member_must_have_a_JSDoc_comment_with_an_override_tag_because_it_overrides_a_member_in_the_base_class_0, Diagnostics.This_member_must_have_an_override_modifier_because_it_overrides_a_member_in_the_base_class_0));
                        error(errorNode, message, TypeToString(baseWithThis));
                    }
                    return MemberOverrideStatus.NeedsOverride;
                }
                if (memberHasAbstractModifier)
                {
                    if (errorNode != null)
                    {
                        error(errorNode, Diagnostics.This_member_must_have_an_override_modifier_because_it_overrides_an_abstract_method_that_is_declared_in_the_base_class_0, TypeToString(baseWithThis));
                    }
                    return MemberOverrideStatus.NeedsOverride;
                }
            }
        }
        else if (memberHasOverrideModifier)
        {
            if (errorNode != null)
            {
                error(errorNode, CoreUtil.IfElse(isJs, Diagnostics.This_member_cannot_have_a_JSDoc_comment_with_an_override_tag_because_its_containing_class_0_does_not_extend_another_class, Diagnostics.This_member_cannot_have_an_override_modifier_because_its_containing_class_0_does_not_extend_another_class), TypeToString(t));
            }
            return MemberOverrideStatus.HasInvalidOverride;
        }

        return MemberOverrideStatus.None;
    }

    internal Symbol getSuggestedSymbolForNonexistentClassMember(string name, Type baseType)
    {
        return getSpellingSuggestionForName(name, getPropertiesOfType(baseType) ?? [], SymbolFlags.ClassMember);
    }

    internal void checkIndexConstraints(Type t, Symbol symbol, bool isStaticIndex)
    {
        var indexInfos = getIndexInfosOfType(t);
        if (len(indexInfos) == 0)
        {
            return;
        }
        foreach (var prop in getPropertiesOfObjectType(t) ?? [])
        {
            if (!(isStaticIndex && (prop.Flags() & SymbolFlags.Prototype) != 0))
            {
                checkIndexConstraintForProperty(t, prop, getLiteralTypeFromProperty(prop, TypeFlags.StringOrNumberLiteralOrUnique, true /*includeNonPublic*/), getNonMissingTypeOfSymbol(prop));
            }
        }
        var typeDeclaration = symbol.ValueDeclaration();
        if (typeDeclaration != null && AstUtil.IsClassLike(typeDeclaration))
        {
            foreach (var member in typeDeclaration.Members() ?? [])
            {
                // Only process instance properties against instance index signatures and static properties against static index signatures
                if (AstUtil.IsStatic(member) == isStaticIndex && !hasBindableName(member))
                {
                    var memberSymbol = getSymbolOfDeclaration(member);
                    checkIndexConstraintForProperty(t, memberSymbol, getTypeOfExpression(member.Name().Expression()), getNonMissingTypeOfSymbol(memberSymbol));
                }
            }
        }
        if (len(indexInfos) > 1)
        {
            foreach (var info in indexInfos ?? [])
            {
                checkIndexConstraintForIndexSignature(t, info);
            }
        }
    }

    internal void checkIndexConstraintForProperty(Type t, Symbol prop, Type propNameType, Type propType)
    {
        var declaration = prop.ValueDeclaration();
        var name = AstUtil.GetNameOfDeclaration(declaration);
        if (name != null && AstUtil.IsPrivateIdentifier(name))
        {
            return;
        }
        var indexInfos = getApplicableIndexInfos(t, propNameType);
        if (len(indexInfos) == 0)
        {
            return;
        }
        Node interfaceDeclaration = null;
        if ((t.objectFlags & ObjectFlags.Interface) != 0)
        {
            interfaceDeclaration = AstUtil.GetDeclarationOfKind(t.symbol, Kind.InterfaceDeclaration);
        }
        Node propDeclaration = null;
        if (declaration != null && AstUtil.IsBinaryExpression(declaration) || name != null && AstUtil.IsComputedPropertyName(name))
        {
            propDeclaration = declaration;
        }
        Node localPropDeclaration = null;
        if (getParentOfSymbol(prop) == t.symbol)
        {
            localPropDeclaration = declaration;
        }
        foreach (var info in indexInfos ?? [])
        {
            Node localIndexDeclaration = null;
            if (info.declaration != null && getParentOfSymbol(getSymbolOfDeclaration(info.declaration)) == t.symbol)
            {
                localIndexDeclaration = info.declaration;
            }
            // We check only when (a) the property is declared in the containing type, or (b) the applicable index signature is declared
            // in the containing type, or (c) the containing type is an interface and no base interface contains both the property and
            // the index signature (i.e. property and index signature are declared in separate inherited interfaces).
            var errorNode = CoreUtil.OrElse(localPropDeclaration, localIndexDeclaration);
            if (errorNode == null && interfaceDeclaration != null && !CoreUtil.Some(getBaseTypes(t), @base =>
                getPropertyOfObjectType(@base, prop.Name()) != null && getIndexTypeOfType(@base, info.keyType) != null))
            {
                errorNode = interfaceDeclaration;
            }
            if (errorNode != null && !isTypeAssignableTo(propType, info.valueType))
            {
                var diagnostic = NewDiagnosticForNode(errorNode, Diagnostics.Property_0_of_type_1_is_not_assignable_to_2_index_type_3, symbolToString(prop), TypeToString(propType), TypeToString(info.keyType), TypeToString(info.valueType));
                if (propDeclaration != null && errorNode != propDeclaration)
                {
                    diagnostic.AddRelatedInfo(NewDiagnosticForNode(propDeclaration, Diagnostics.X_0_is_declared_here, symbolToString(prop)));
                }
                addDiagnostic(diagnostic);
            }
        }
    }

    internal void checkIndexConstraintForIndexSignature(Type t, IndexInfo checkInfo)
    {
        var declaration = checkInfo.declaration;
        var indexInfos = getApplicableIndexInfos(t, checkInfo.keyType);
        if (len(indexInfos) == 0)
        {
            return;
        }
        Node interfaceDeclaration = null;
        if ((t.objectFlags & ObjectFlags.Interface) != 0)
        {
            interfaceDeclaration = AstUtil.GetDeclarationOfKind(t.symbol, Kind.InterfaceDeclaration);
        }
        Node localCheckDeclaration = null;
        if (declaration != null && getParentOfSymbol(getSymbolOfDeclaration(declaration)) == t.symbol)
        {
            localCheckDeclaration = declaration;
        }
        foreach (var info in indexInfos ?? [])
        {
            if (info == checkInfo)
            {
                continue;
            }
            Node localIndexDeclaration = null;
            if (info.declaration != null && getParentOfSymbol(getSymbolOfDeclaration(info.declaration)) == t.symbol)
            {
                localIndexDeclaration = info.declaration;
            }
            // We check only when (a) the check index signature is declared in the containing type, or (b) the applicable index
            // signature is declared in the containing type, or (c) the containing type is an interface and no base interface contains
            // both index signatures (i.e. the index signatures are declared in separate inherited interfaces).
            var errorNode = CoreUtil.OrElse(localCheckDeclaration, localIndexDeclaration);
            if (errorNode == null && interfaceDeclaration != null && !CoreUtil.Some(getBaseTypes(t), @base =>
                getIndexInfoOfType(@base, checkInfo.keyType) != null && getIndexTypeOfType(@base, info.keyType) != null))
            {
                errorNode = interfaceDeclaration;
            }
            if (errorNode != null && !isTypeAssignableTo(checkInfo.valueType, info.valueType))
            {
                error(errorNode, Diagnostics.X_0_index_type_1_is_not_assignable_to_2_index_type_3, TypeToString(checkInfo.keyType), TypeToString(checkInfo.valueType), TypeToString(info.keyType), TypeToString(info.valueType));
            }
        }
    }

    internal void checkClassOrInterfaceForDuplicateIndexSignatures(Node node)
    {
        // Only check the type once
        ref var links = ref declaredTypeLinks.Get(getSymbolOfDeclaration(node));
        if (!links.indexSignaturesChecked)
        {
            links.indexSignaturesChecked = true;
            checkTypeForDuplicateIndexSignatures(node);
        }
    }

    internal void checkTypeForDuplicateIndexSignatures(Node node)
    {
        // TypeScript 1.0 spec (April 2014)
        // 3.7.4: An object type can contain at most one string index signature and one numeric index signature.
        // 8.5: A class declaration can have at most one string index member declaration and one numeric index member declaration
        var indexSymbol = getIndexSymbol(getSymbolOfDeclaration(node));
        if (indexSymbol == null || len(indexSymbol.Declarations()) <= 1)
        {
            return;
        }
        var indexSignatureMap = new Dictionary<Type, List<Node>>();
        foreach (var declaration in indexSymbol.Declarations() ?? [])
        {
            if (AstUtil.IsIndexSignatureDeclaration(declaration))
            {
                var parameters = declaration.Parameters();
                if (len(parameters) == 1 && parameters[0].Type() != null)
                {
                    foreach (var t in getTypeFromTypeNode(parameters[0].Type()).Distributed() ?? [])
                    {
                        if (!indexSignatureMap.TryGetValue(t, out var list))
                        {
                            list = new();
                            indexSignatureMap[t] = list;
                        }
                        list.Add(declaration);
                    }
                }
            }
            // Do nothing for late-bound index signatures: allow these to duplicate one another and explicit indexes
        }
        foreach (var (t, declarations) in indexSignatureMap)
        {
            if (declarations.Count > 1)
            {
                foreach (var declaration in declarations ?? [])
                {
                    error(declaration, Diagnostics.Duplicate_index_signature_for_type_0, TypeToString(t));
                }
            }
        }
    }

    internal void checkPropertyInitialization(Node node)
    {
        if (!strictNullChecks || !strictPropertyInitialization || (node.Flags & NodeFlags.Ambient) != 0)
        {
            return;
        }
        var constructor = AstUtil.FindConstructorDeclaration(node);
        foreach (var member in node.Members() ?? [])
        {
            if ((member.ModifierFlags() & ModifierFlags.Ambient) != 0)
            {
                continue;
            }
            if (!AstUtil.IsStatic(member) && isPropertyWithoutInitializer(member))
            {
                var propName = member.Name();
                if (AstUtil.IsIdentifier(propName) || AstUtil.IsPrivateIdentifier(propName) || AstUtil.IsComputedPropertyName(propName))
                {
                    var t = getTypeOfSymbol(getSymbolOfDeclaration(member));
                    if (!((t.flags & TypeFlags.AnyOrUnknown) != 0 || containsUndefinedType(t)))
                    {
                        if (constructor == null || !isPropertyInitializedInConstructor(propName, t, constructor))
                        {
                            error(member.Name(), Diagnostics.Property_0_has_no_initializer_and_is_not_definitely_assigned_in_the_constructor, ScannerUtil.DeclarationNameToString(propName));
                        }
                    }
                }
            }
        }
    }

    internal bool isPropertyWithoutInitializer(Node node) =>
        AstUtil.IsPropertyDeclaration(node) && !AstUtil.HasAbstractModifier(node) && !isExclamationToken(node.PostfixToken()) && node.Initializer() == null;

    internal bool isPropertyInitializedInStaticBlocks(Node propName, Type propType, Node[] staticBlocks, int startPos, int endPos)
    {
        foreach (var staticBlock in staticBlocks)
        {
            // static block must be within the provided range as they are evaluated in document order (unlike constructors)
            if (staticBlock.Pos() >= startPos && staticBlock.Pos() <= endPos)
            {
                var reference = factory.NewPropertyAccessExpression(factory.NewKeywordExpression(Kind.ThisKeyword), null, propName, NodeFlags.None);
                reference.Expression().Parent = reference;
                reference.Parent = staticBlock;
                reference.FlowNodeData().FlowNode = staticBlock.AsClassStaticBlockDeclaration().ReturnFlowNode;
                var flowType = getFlowTypeOfReferenceEx(reference, propType, getOptionalType(propType, false), null, null);
                if (!containsUndefinedType(flowType))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal bool isPropertyInitializedInConstructor(Node propName, Type propType, Node constructor)
    {
        Node reference;
        if (AstUtil.IsComputedPropertyName(propName))
        {
            reference = factory.NewElementAccessExpression(factory.NewKeywordExpression(Kind.ThisKeyword), null, propName.Expression(), NodeFlags.None);
        }
        else
        {
            reference = factory.NewPropertyAccessExpression(factory.NewKeywordExpression(Kind.ThisKeyword), null, propName, NodeFlags.None);
        }
        reference.Expression().Parent = reference;
        reference.Parent = constructor;
        reference.FlowNodeData().FlowNode = constructor.AsConstructorDeclaration().ReturnFlowNode;
        var flowType = getFlowTypeOfReferenceEx(reference, propType, getOptionalType(propType, false), null, null);
        return !containsUndefinedType(flowType);
    }

    internal void checkInterfaceDeclaration(Node node)
    {
        if (!checkGrammarModifiers(node))
        {
            checkGrammarInterfaceDeclaration(node.AsInterfaceDeclaration());
        }
        if (!containerAllowsBlockScopedVariable(node.Parent))
        {
            grammarErrorOnNode(node, Diagnostics.X_0_declarations_can_only_be_declared_inside_a_block, "interface");
        }
        checkTypeParameters(node.TypeParameters());
        checkTypeNameIsReserved(node.Name(), Diagnostics.Interface_name_cannot_be_0);
        checkExportsOnMergedDeclarations(node);
        var symbol = getSymbolOfDeclaration(node);
        checkTypeParameterListsIdentical(symbol);
        // Check once per checker, but report on the first interface declaration,
        // independently of which declaration is checked first.
        ref var links = ref declaredTypeLinks.Get(symbol);
        if (!links.interfaceChecked)
        {
            links.interfaceChecked = true;
            var firstInterfaceDeclaration = AstUtil.GetDeclarationOfKind(symbol, Kind.InterfaceDeclaration);
            var t = getDeclaredTypeOfSymbol(symbol);
            var typeWithThis = getTypeWithThisArgument(t, null, false);
            // run subsequent checks only if first set succeeded
            if (checkInheritedPropertiesAreIdentical(t, firstInterfaceDeclaration.Name()))
            {
                foreach (var baseType in getBaseTypes(t) ?? [])
                {
                    var message = Diagnostics.Interface_0_incorrectly_extends_interface_1;
                    if ((baseType.flags & TypeFlags.TypeParameter) != 0)
                    {
                        message = Diagnostics.Interface_0_cannot_extend_type_parameter_1;
                    }
                    checkTypeAssignableTo(typeWithThis, getTypeWithThisArgument(baseType, t.AsInterfaceType().thisType, false), firstInterfaceDeclaration.Name(), message);
                }
                checkIndexConstraints(t, symbol /*isStaticIndex*/, false);
            }
        }
        checkObjectTypeForDuplicateDeclarations(node, false /*checkPrivateNames*/);
        foreach (var heritageElement in AstUtil.GetExtendsHeritageClauseElements(node) ?? [])
        {
            if (AstUtil.IsExpressionWithTypeArguments(heritageElement))
            {
                var expr = heritageElement.Expression();
                if (!AstUtil.IsEntityNameExpression(expr) || AstUtil.IsOptionalChain(expr))
                {
                    error(expr, Diagnostics.An_interface_can_only_extend_an_identifier_Slashqualified_name_with_optional_type_arguments);
                }
            }
            checkTypeReferenceNode(heritageElement);
        }
        checkSourceElements(node.Members());
        checkClassOrInterfaceForDuplicateIndexSignatures(node);
        registerForUnusedIdentifiersCheck(node);
    }

    internal bool checkInheritedPropertiesAreIdentical(Type t, Node typeNode)
    {
        var baseTypes = getBaseTypes(t);
        if (len(baseTypes) < 2)
        {
            return true;
        }
        var seen = new Dictionary<string, InheritanceInfo>();
        foreach (var (id, p) in resolveDeclaredMembers(t).declaredMembers.All())
        {
            if (isNamedMember(p, id))
            {
                seen[p.Name()] = new InheritanceInfo { prop = p, containingType = t };
            }
        }
        var identical = true;
        foreach (var @base in baseTypes)
        {
            var properties = getPropertiesOfType(getTypeWithThisArgument(@base, t.AsInterfaceType().thisType, false));
            foreach (var prop in properties ?? [])
            {
                if (!seen.TryGetValue(prop.Name(), out var existing))
                {
                    seen[prop.Name()] = new InheritanceInfo { prop = prop, containingType = @base };
                }
                else
                {
                    var isInheritedProperty = existing.containingType != t;
                    if (isInheritedProperty && !isPropertyIdenticalTo(existing.prop, prop))
                    {
                        identical = false;
                        var typeName1 = TypeToString(existing.containingType);
                        var typeName2 = TypeToString(@base);
                        var errorInfo = NewDiagnosticForNode(typeNode, Diagnostics.Named_property_0_of_types_1_and_2_are_not_identical, symbolToString(prop), typeName1, typeName2);
                        addDiagnostic(AstUtil.NewDiagnosticChain(errorInfo, Diagnostics.Interface_0_cannot_simultaneously_extend_types_1_and_2, TypeToString(t), typeName1, typeName2));
                    }
                }
            }
        }
        return identical;
    }

    internal bool isPropertyIdenticalTo(Symbol sourceProp, Symbol targetProp) =>
        compareProperties(sourceProp, targetProp, compareTypesIdentical) != Ternary.False;

    internal void checkEnumDeclaration(Node node)
    {
        checkGrammarModifiers(node);
        checkCollisionsForDeclarationName(node, node.Name());
        checkExportsOnMergedDeclarations(node);
        checkSourceElements(node.Members());

        if (shouldCheckErasableSyntax(node) && (node.Flags & NodeFlags.Ambient) == 0)
        {
            error(node, Diagnostics.This_syntax_is_not_allowed_when_erasableSyntaxOnly_is_enabled);
        }

        computeEnumMemberValues(node);
        // Spec 2014 - Section 9.3:
        // It isn't possible for one enum declaration to continue the automatic numbering sequence of another,
        // and when an enum type has multiple declarations, only one declaration is permitted to omit a value
        // for the first member.
        //
        // Only perform this check once per symbol
        var enumSymbol = getSymbolOfDeclaration(node);
        ref var links = ref declaredTypeLinks.Get(enumSymbol);
        if (!links.enumChecked)
        {
            links.enumChecked = true;
            if (len(enumSymbol.Declarations()) > 1)
            {
                var firstEnumDeclaration = AstUtil.GetDeclarationOfKind(enumSymbol, Kind.EnumDeclaration);
                var enumIsConst = AstUtil.IsEnumConst(firstEnumDeclaration);
                // check that const is placed\omitted on all enum declarations
                foreach (var decl in enumSymbol.Declarations() ?? [])
                {
                    if (AstUtil.IsEnumDeclaration(decl) && AstUtil.IsEnumConst(decl) != enumIsConst)
                    {
                        error(AstUtil.GetNameOfDeclaration(decl), Diagnostics.Enum_declarations_must_all_be_const_or_non_const);
                    }
                }
            }
            var seenEnumMissingInitialInitializer = false;
            foreach (var declaration in enumSymbol.Declarations() ?? [])
            {
                // return true if we hit a violation of the rule, false otherwise
                if (declaration.Kind != Kind.EnumDeclaration)
                {
                    continue;
                }
                var members = declaration.Members();
                if (len(members) == 0)
                {
                    continue;
                }
                var firstEnumMember = members[0];
                if (firstEnumMember.Initializer() == null)
                {
                    if (seenEnumMissingInitialInitializer)
                    {
                        error(firstEnumMember.Name(), Diagnostics.In_an_enum_with_multiple_declarations_only_one_declaration_can_omit_an_initializer_for_its_first_enum_element);
                    }
                    else
                    {
                        seenEnumMissingInitialInitializer = true;
                    }
                }
            }
        }
    }

    internal void checkEnumMember(Node node)
    {
        if (AstUtil.IsPrivateIdentifier(node.Name()))
        {
            error(node, Diagnostics.An_enum_member_cannot_be_named_with_a_private_identifier);
        }
        if (AstUtil.IsComputedPropertyName(node.Name()))
        {
            checkExpression(node.Name().Expression());
        }
        if (node.Initializer() != null)
        {
            checkExpression(node.Initializer());
        }
    }

    internal void checkModuleDeclaration(Node node)
    {
        var body = node.Body();
        if (body != null)
        {
            checkSourceElement(body);
            if (!AstUtil.IsGlobalScopeAugmentation(node))
            {
                registerForUnusedIdentifiersCheck(node);
            }
        }
        var isGlobalAugmentation = AstUtil.IsGlobalScopeAugmentation(node);
        var inAmbientContext = (node.Flags & NodeFlags.Ambient) != 0;
        if (isGlobalAugmentation && !inAmbientContext)
        {
            error(node.Name(), Diagnostics.Augmentations_for_the_global_scope_should_have_declare_modifier_unless_they_appear_in_already_ambient_context);
        }
        var attributes = node.AsModuleDeclaration().Attributes;
        if (attributes != null)
        {
            checkImportAttributesType(attributes);
        }
        var isAmbientExternalModule = AstUtil.IsAmbientModule(node);
        var contextErrorMessage = CoreUtil.IfElse(isAmbientExternalModule,
            Diagnostics.An_ambient_module_declaration_is_only_allowed_at_the_top_level_in_a_file,
            Diagnostics.A_namespace_declaration_is_only_allowed_at_the_top_level_of_a_namespace_or_module);
        if (checkGrammarModuleElementContext(node, contextErrorMessage))
        {
            // If we hit a module declaration in an illegal context, just bail out to avoid cascading errors.
            return;
        }
        if (!checkGrammarModifiers(node))
        {
            if (!inAmbientContext && AstUtil.IsStringLiteral(node.Name()))
            {
                grammarErrorOnNode(node.Name(), Diagnostics.Only_ambient_modules_can_use_quoted_names);
            }
        }
        if (AstUtil.IsIdentifier(node.Name()))
        {
            checkCollisionsForDeclarationName(node, node.Name());
            if (node.AsModuleDeclaration().Keyword == Kind.ModuleKeyword)
            {
                error(node.Name(), Diagnostics.A_namespace_declaration_should_not_be_declared_using_the_module_keyword_Please_use_the_namespace_keyword_instead);
            }
        }
        checkExportsOnMergedDeclarations(node);
        var symbol = getSymbolOfDeclaration(node);
        // The following checks only apply on a non-ambient instantiated module declaration.
        if ((symbol.Flags() & SymbolFlags.ValueModule) != 0 && !inAmbientContext && isInstantiatedModule(node, compilerOptions.ShouldPreserveConstEnums()))
        {
            if (shouldCheckErasableSyntax(node))
            {
                error(node, Diagnostics.This_syntax_is_not_allowed_when_erasableSyntaxOnly_is_enabled);
            }
            if (compilerOptions.GetIsolatedModules() && AstUtil.GetSourceFileOfNode(node).ExternalModuleIndicator == null)
            {
                // This could be loosened a little if needed. The only problem we are trying to avoid is unqualified
                // references to namespace members declared in other files. But use of namespaces is discouraged anyway,
                // so for now we will just not allow them in scripts, which is the only place they can merge cross-file.
                error(node.Name(), Diagnostics.Namespaces_are_not_allowed_in_global_script_files_when_0_is_enabled_If_this_file_is_not_intended_to_be_a_global_script_set_moduleDetection_to_force_or_add_an_empty_export_statement, getIsolatedModulesLikeFlagName());
            }
            if (len(symbol.Declarations()) > 1)
            {
                var firstNonAmbientClassOrFunc = getFirstNonAmbientClassOrFunctionDeclaration(symbol);
                if (firstNonAmbientClassOrFunc != null)
                {
                    if (AstUtil.GetSourceFileOfNode(node) != AstUtil.GetSourceFileOfNode(firstNonAmbientClassOrFunc))
                    {
                        error(node.Name(), Diagnostics.A_namespace_declaration_cannot_be_in_a_different_file_from_a_class_or_function_with_which_it_is_merged);
                    }
                    else if (node.Pos() < firstNonAmbientClassOrFunc.Pos())
                    {
                        error(node.Name(), Diagnostics.A_namespace_declaration_cannot_be_located_prior_to_a_class_or_function_with_which_it_is_merged);
                    }
                }
            }
            if (compilerOptions.VerbatimModuleSyntax.IsTrue() && AstUtil.IsSourceFile(node.Parent) && (node.ModifierFlags() & ModifierFlags.Export) != 0 && program.GetEmitModuleFormatOfFile(node.Parent.AsSourceFile()) == ModuleKind.CommonJS)
            {
                var exportModifier = CoreUtil.Find(node.ModifierNodes(), m => m.Kind == Kind.ExportKeyword);
                error(exportModifier, Diagnostics.A_top_level_export_modifier_cannot_be_used_on_value_declarations_in_a_CommonJS_module_when_verbatimModuleSyntax_is_enabled);
            }
        }
        if (isAmbientExternalModule)
        {
            if (AstUtil.IsExternalModuleAugmentation(node))
            {
                if (attributes != null)
                {
                    error(attributes, Diagnostics.Import_attributes_are_not_allowed_on_a_module_augmentation);
                }
                // body of the augmentation should be checked for consistency only if augmentation was applied to its target (either global scope or module)
                // otherwise we'll be swamped in cascading errors.
                // We can detect if augmentation was applied using following rules:
                // - augmentation for a global scope is always applied
                // - augmentation for some external module is applied if symbol for augmentation is merged (it was combined with target module).
                var checkBody = isGlobalAugmentation || (getSymbolOfDeclaration(node).Flags() & SymbolFlags.Transient) != 0;
                if (checkBody && node.Body() != null)
                {
                    foreach (var statement in node.Body().Statements() ?? [])
                    {
                        checkModuleAugmentationElement(statement);
                    }
                }
            }
            else if (AstUtil.IsGlobalSourceFile(node.Parent))
            {
                if (isGlobalAugmentation)
                {
                    error(node.Name(), Diagnostics.Augmentations_for_the_global_scope_can_only_be_directly_nested_in_external_modules_or_ambient_module_declarations);
                }
                else if (TsPathUtil.IsExternalModuleNameRelative(node.Name().Text()))
                {
                    error(node.Name(), Diagnostics.Ambient_module_declaration_cannot_specify_relative_module_name);
                }
            }
            else
            {
                if (isGlobalAugmentation)
                {
                    error(node.Name(), Diagnostics.Augmentations_for_the_global_scope_can_only_be_directly_nested_in_external_modules_or_ambient_module_declarations);
                }
                else
                {
                    // Node is not an augmentation and is not located on the script level.
                    // This means that this is declaration of ambient module that is located in other module or namespace which is prohibited.
                    error(node.Name(), Diagnostics.Ambient_modules_cannot_be_nested_in_other_modules_or_namespaces);
                }
            }
        }
    }

    internal void checkImportAttributesType(Node attributes)
    {
        checkGrammarImportAttributesType(attributes.AsTypeLiteralNode());
        checkSourceElement(attributes);
        var importAttributesType = getGlobalImportAttributesTypeChecked();
        var moduleAttributesType = getTypeOfModuleDeclarationImportAttributes(attributes);
        if (importAttributesType != emptyObjectType)
        {
            checkTypeAssignableTo(moduleAttributesType, importAttributesType, attributes, null);
        }
    }

    internal Type getTypeOfModuleDeclarationImportAttributes(Node attributes)
    {
        if (attributes == null)
        {
            return emptyObjectType;
        }
        return getTypeFromTypeNode(attributes);
    }

    internal Type getTypeOfModuleImportAttributes(Symbol symbol)
    {
        if (moduleImportAttributesTypes.TryGetValue(symbol, out var cached))
        {
            return cached;
        }
        Type result;
        var moduleDecl = CoreUtil.Find(symbol.Declarations(), AstUtil.IsModuleWithStringLiteralName);
        if (moduleDecl == null)
        {
            result = emptyObjectType;
        }
        else
        {
            result = getTypeOfModuleDeclarationImportAttributes(moduleDecl.AsModuleDeclaration().Attributes);
        }
        moduleImportAttributesTypes[symbol] = result;
        return result;
    }

    internal string getIsolatedModulesLikeFlagName() =>
        CoreUtil.IfElse(compilerOptions.VerbatimModuleSyntax.IsTrue(), "verbatimModuleSyntax", "isolatedModules");

    internal void checkModuleAugmentationElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableStatement:
                // error each individual name in variable statement instead of marking the entire variable statement
                foreach (var decl in node.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes ?? [])
                {
                    checkModuleAugmentationElement(decl);
                }
                break;
            case Kind.ExportAssignment:
            case Kind.ExportDeclaration:
                grammarErrorOnFirstToken(node, Diagnostics.Exports_and_export_assignments_are_not_permitted_in_module_augmentations);
                break;
            case Kind.ImportEqualsDeclaration:
                // import a = e.x; in module augmentation is ok, but not import a = require('fs)
                if (AstUtil.IsInternalModuleImportEqualsDeclaration(node))
                {
                    break;
                }
                goto case Kind.ImportDeclaration;
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                grammarErrorOnFirstToken(node, Diagnostics.Imports_are_not_permitted_in_module_augmentations_Consider_moving_them_to_the_enclosing_external_module);
                break;
            case Kind.BindingElement:
            case Kind.VariableDeclaration:
                var name = node.Name();
                if (AstUtil.IsBindingPattern(name))
                {
                    foreach (var el in name.Elements() ?? [])
                    {
                        // mark individual names in binding pattern
                        checkModuleAugmentationElement(el);
                    }
                }
                break;
        }
    }

    internal void checkImportDeclaration(Node node)
    {
        // Grammar checking
        Message diagnostic;
        if (AstUtil.IsInJSFile(node))
        {
            diagnostic = Diagnostics.An_import_declaration_can_only_be_used_at_the_top_level_of_a_module;
        }
        else
        {
            diagnostic = Diagnostics.An_import_declaration_can_only_be_used_at_the_top_level_of_a_namespace_or_module;
        }
        if (checkGrammarModuleElementContext(node, diagnostic))
        {
            // If we hit an import declaration in an illegal context, just bail out to avoid cascading errors.
            checkExternalModuleNameInGlobalScope(node);
            return;
        }
        if (!checkGrammarModifiers(node) && node.Modifiers() != null)
        {
            grammarErrorOnFirstToken(node, Diagnostics.An_import_declaration_cannot_have_modifiers);
        }
        if (checkExternalImportOrExportDeclaration(node))
        {
            var attributes = AstUtil.GetImportAttributes(node);
            Symbol resolvedModule = null;
            var importClause = node.ImportClause();
            var moduleSpecifier = node.ModuleSpecifier();
            if (importClause != null && !checkGrammarImportClause(importClause.AsImportClause()))
            {
                if (importClause.Name() != null)
                {
                    checkImportBinding(importClause);
                }
                var needsImportStar = false;
                var namedBindings = importClause.AsImportClause().NamedBindings;
                if (namedBindings != null)
                {
                    if (AstUtil.IsNamespaceImport(namedBindings))
                    {
                        checkImportBinding(namedBindings);
                        if (program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.CommonJS)
                        {
                            // import * as ns from "foo";
                            needsImportStar = true;
                            checkExternalEmitHelpers(node, ExternalEmitHelpers.ImportStar);
                        }
                    }
                    else
                    {
                        resolvedModule = resolveExternalModuleName(node, node.ModuleSpecifier(), false, getTypeFromImportAttributes(attributes));
                        if (resolvedModule != null)
                        {
                            foreach (var binding in namedBindings.Elements() ?? [])
                            {
                                checkImportBinding(binding);
                            }
                        }
                    }
                }
                if (importClause.Name() != null &&
                    !needsImportStar &&
                    program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.CommonJS)
                {
                    // import d from "foo";
                    checkExternalEmitHelpers(node, ExternalEmitHelpers.ImportDefault);
                }

                if (!importClause.IsTypeOnly() &&
                    ModuleKind.Node18 <= moduleKind && moduleKind <= ModuleKind.NodeNext &&
                    isOnlyImportableAsDefault(moduleSpecifier, resolvedModule, getTypeFromImportAttributes(attributes)) &&
                    !hasTypeJsonImportAttribute(node))
                {
                    error(moduleSpecifier, Diagnostics.Importing_a_JSON_file_into_an_ECMAScript_module_requires_a_type_Colon_json_import_attribute_when_module_is_set_to_0, moduleKind.String());
                }
            }
            else if (compilerOptions.NoUncheckedSideEffectImports.IsTrueOrUnknown() && importClause == null)
            {
                var ignoreErrors = compilerOptions.NoCheck.IsTrue();
                Message errorMessage = null;
                if (!ignoreErrors)
                {
                    errorMessage = Diagnostics.Cannot_find_module_or_type_declarations_for_side_effect_import_of_0;
                }
                resolveExternalModuleNameWorker(node, moduleSpecifier, errorMessage, ignoreErrors, false /*isForAugmentation*/, getTypeFromImportAttributes(attributes));
            }
        }
        checkImportAttributes(node);
    }

    internal bool checkExternalImportOrExportDeclaration(Node node)
    {
        var moduleName = AstUtil.GetExternalModuleName(node);
        if (moduleName == null || AstUtil.NodeIsMissing(moduleName))
        {
            // Should be a parse error.
            return false;
        }
        if (!AstUtil.IsStringLiteral(moduleName))
        {
            error(moduleName, Diagnostics.String_literal_expected);
            return false;
        }
        var inAmbientExternalModule = AstUtil.IsModuleBlock(node.Parent) && AstUtil.IsAmbientModule(node.Parent.Parent);
        if (!AstUtil.IsSourceFile(node.Parent) && !inAmbientExternalModule)
        {
            error(moduleName, CoreUtil.IfElse(AstUtil.IsExportDeclaration(node), Diagnostics.Export_declarations_are_not_permitted_in_a_namespace, Diagnostics.Import_declarations_in_a_namespace_cannot_reference_a_module));
            return false;
        }
        if (inAmbientExternalModule && TsPathUtil.IsExternalModuleNameRelative(moduleName.Text()))
        {
            // we have already reported errors on top level imports/exports in external module augmentations in checkModuleDeclaration
            // no need to do this again.
            if (!isTopLevelInExternalModuleAugmentation(node))
            {
                // TypeScript 1.0 spec (April 2013): 12.1.6
                // An ExternalImportDeclaration in an AmbientExternalModuleDeclaration may reference
                // other external modules only through top - level external module names.
                // Relative external module names are not permitted.
                error(node, Diagnostics.Import_or_export_declaration_in_an_ambient_module_declaration_cannot_reference_module_through_relative_module_name);
                return false;
            }
        }
        if (!AstUtil.IsImportEqualsDeclaration(node))
        {
            var attributes = AstUtil.GetImportAttributes(node);
            if (attributes != null)
            {
                if (checkGrammarImportAttributeValues(attributes.AsImportAttributes()))
                {
                    return false;
                }
            }
        }
        return true;
    }

    internal void checkImportBinding(Node node)
    {
        checkCollisionsForDeclarationName(node, node.Name());
        checkAliasSymbol(node);
        if (AstUtil.IsImportSpecifier(node))
        {
            checkModuleExportName(node.PropertyName(), true /*allowStringLiteral*/);
            if (AstUtil.ModuleExportNameIsDefault(node.PropertyNameOrName()) &&
                program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.CommonJS)
            {
                checkExternalEmitHelpers(node, ExternalEmitHelpers.ImportDefault);
            }
        }
    }

    internal void checkModuleExportName(Node name, bool allowStringLiteral)
    {
        if (name == null || name.Kind != Kind.StringLiteral)
        {
            return;
        }
        if (!allowStringLiteral)
        {
            grammarErrorOnNode(name, Diagnostics.Identifier_expected);
        }
        else if (moduleKind == ModuleKind.ES2015 || moduleKind == ModuleKind.ES2020)
        {
            if (!AstUtil.GetSourceFileOfNode(name).IsDeclarationFile)
            {
                grammarErrorOnNode(name, Diagnostics.String_literal_import_and_export_names_are_not_supported_when_the_module_flag_is_set_to_es2015_or_es2020);
            }
        }
    }

    internal void checkImportAttributes(Node declaration)
    {
        var node = AstUtil.GetImportAttributes(declaration);
        if (node == null)
        {
            return;
        }
        var importAttributesType = getGlobalImportAttributesTypeChecked();
        if (importAttributesType != emptyObjectType)
        {
            checkTypeAssignableTo(getTypeFromImportAttributes(node), getNullableType(importAttributesType, TypeFlags.Undefined), node, null);
        }
        var isTypeOnly = AstUtil.IsExclusivelyTypeOnlyImportOrExport(declaration) || AstUtil.IsImportTypeNode(declaration);
        var @override = getResolutionModeOverride(node.AsImportAttributes(), isTypeOnly);
        if (isTypeOnly)
        {
            return; // Other grammar checks do not apply to type-only imports with import attributes
        }

        if (!moduleKind.SupportsImportAttributes())
        {
            grammarErrorOnNode(node, Diagnostics.Import_attributes_are_only_supported_when_the_module_option_is_set_to_esnext_node18_node20_nodenext_or_preserve);
            return;
        }

        var moduleSpecifier = AstUtil.GetExternalModuleName(declaration);
        if (moduleSpecifier != null)
        {
            if (getEmitSyntaxForModuleSpecifierExpression(moduleSpecifier) == ModuleKind.CommonJS)
            {
                grammarErrorOnNode(node, Diagnostics.Import_attributes_are_not_allowed_on_statements_that_compile_to_CommonJS_require_calls);
                return;
            }
        }

        if (@override != ModuleKind.None)
        {
            grammarErrorOnNode(node, Diagnostics.X_resolution_mode_can_only_be_set_for_type_only_imports);
        }
    }

    internal Type getTypeFromImportAttributes(Node node)
    {
        if (node == null)
        {
            return null;
        }
        if (AstUtil.IsImportAttributes(node))
        {
            return checkImportAttributesExpression(node);
        }
        return checkExpressionCached(node);
    }

    internal Type checkImportAttributesExpression(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var symbol = newSymbol(SymbolFlags.ObjectLiteral, AstUtil.InternalSymbolNameImportAttributes);
            var members = AstUtil.NewSymbolTable();
            foreach (var attribute in node.AsImportAttributes().Attributes.Nodes ?? [])
            {
                var member = newSymbol(SymbolFlags.Property, attribute.Name().Text());
                valueSymbolLinks.Get(member).resolvedType = getRegularTypeOfLiteralType(checkExpressionCached(attribute.AsImportAttribute().Value));
                members.Set(member.Name(), member);
            }
            var t = newAnonymousType(symbol, members, null, null, null);
            t.objectFlags |= ObjectFlags.ObjectLiteral | ObjectFlags.NonInferrableType;
            links.resolvedType = t;
        }
        return links.resolvedType;
    }

    internal Type getImportAttributesTypeForModuleSpecifier(Node moduleSpecifier)
    {
        var parent = moduleSpecifier.Parent;
        if (AstUtil.IsImportDeclarationOrJSImportDeclaration(parent) || AstUtil.IsExportDeclaration(parent))
        {
            return getTypeFromImportAttributes(AstUtil.GetImportAttributes(parent));
        }
        else if (AstUtil.IsLiteralTypeNode(parent) && AstUtil.IsLiteralImportTypeNode(parent.Parent))
        {
            return getTypeFromImportAttributes(AstUtil.GetImportAttributes(parent.Parent));
        }
        else if (AstUtil.IsImportCall(parent) && len(parent.Arguments()) > 1)
        {
            var options = parent.Arguments()[1];
            return getTypeOfPropertyOfType(checkExpressionCached(options), "with");
        }
        return null;
    }

    internal void checkImportEqualsDeclaration(Node node)
    {
        var diagnostic = CoreUtil.IfElse(AstUtil.IsInJSFile(node),
            Diagnostics.An_import_declaration_can_only_be_used_at_the_top_level_of_a_module,
            Diagnostics.An_import_declaration_can_only_be_used_at_the_top_level_of_a_namespace_or_module);
        if (checkGrammarModuleElementContext(node, diagnostic))
        {
            checkExternalModuleNameInGlobalScope(node);
            return; // If we hit an import declaration in an illegal context, just bail out to avoid cascading errors.
        }
        checkGrammarModifiers(node);
        if (shouldCheckErasableSyntax(node) && (node.Flags & NodeFlags.Ambient) == 0)
        {
            error(node, Diagnostics.This_syntax_is_not_allowed_when_erasableSyntaxOnly_is_enabled);
        }
        if (AstUtil.IsInternalModuleImportEqualsDeclaration(node) || checkExternalImportOrExportDeclaration(node))
        {
            checkImportBinding(node);
            markLinkedReferences(node, ReferenceHint.ExportImportEquals, null, null);
            var moduleReference = node.AsImportEqualsDeclaration().ModuleReference;
            if (!AstUtil.IsExternalModuleReference(moduleReference))
            {
                var target = resolveAlias(getSymbolOfDeclaration(node));
                if (target != unknownSymbol)
                {
                    var targetFlags = getSymbolFlags(target);
                    if ((targetFlags & SymbolFlags.Value) != 0)
                    {
                        // Target is a value symbol, check that it is not hidden by a local declaration with the same name
                        var moduleName = AstUtil.GetFirstIdentifier(moduleReference);
                        if ((resolveEntityName(moduleName, SymbolFlags.Value | SymbolFlags.Namespace, false, false, null).Flags() & SymbolFlags.Namespace) == 0)
                        {
                            error(moduleName, Diagnostics.Module_0_is_hidden_by_a_local_declaration_with_the_same_name, ScannerUtil.DeclarationNameToString(moduleName));
                        }
                    }
                    if ((targetFlags & SymbolFlags.Type) != 0)
                    {
                        checkTypeNameIsReserved(node.Name(), Diagnostics.Import_name_cannot_be_0);
                    }
                }
                if (node.IsTypeOnly())
                {
                    grammarErrorOnNode(node, Diagnostics.An_import_alias_cannot_use_import_type);
                }
            }
            else
            {
                if (ModuleKind.ES2015 <= moduleKind && moduleKind <= ModuleKind.ESNext && !node.IsTypeOnly() && (node.Flags & NodeFlags.Ambient) == 0)
                {
                    // Import equals declaration cannot be emitted as ESM
                    grammarErrorOnNode(node, Diagnostics.Import_assignment_cannot_be_used_when_targeting_ECMAScript_modules_Consider_using_import_Asterisk_as_ns_from_mod_import_a_from_mod_import_d_from_mod_or_another_module_format_instead);
                }
            }
        }
    }

    internal void checkExportDeclaration(Node node)
    {
        var diagnostic = CoreUtil.IfElse(AstUtil.IsInJSFile(node),
            Diagnostics.An_export_declaration_can_only_be_used_at_the_top_level_of_a_module,
            Diagnostics.An_export_declaration_can_only_be_used_at_the_top_level_of_a_namespace_or_module);
        if (checkGrammarModuleElementContext(node, diagnostic))
        {
            checkExternalModuleNameInGlobalScope(node);
            return; // If we hit an export in an illegal context, just bail out to avoid cascading errors.
        }
        var exportDecl = node.AsExportDeclaration();
        if (!checkGrammarModifiers(node) && exportDecl.Modifiers() != null)
        {
            grammarErrorOnFirstToken(node, Diagnostics.An_export_declaration_cannot_have_modifiers);
        }
        checkGrammarExportDeclaration(exportDecl);
        if (exportDecl.ModuleSpecifier == null || checkExternalImportOrExportDeclaration(node))
        {
            if (exportDecl.ExportClause != null && !AstUtil.IsNamespaceExport(exportDecl.ExportClause))
            {
                // export { x, y }
                // export { x, y } from "foo"
                foreach (var binding in exportDecl.ExportClause.Elements() ?? [])
                {
                    checkExportSpecifier(binding);
                }
                var inAmbientExternalModule = AstUtil.IsModuleBlock(node.Parent) && AstUtil.IsAmbientModule(node.Parent.Parent);
                var inAmbientNamespaceDeclaration = !inAmbientExternalModule && AstUtil.IsModuleBlock(node.Parent) && exportDecl.ModuleSpecifier == null && (node.Flags & NodeFlags.Ambient) != 0;
                if (!AstUtil.IsSourceFile(node.Parent) && !inAmbientExternalModule && !inAmbientNamespaceDeclaration)
                {
                    error(node, Diagnostics.Export_declarations_are_not_permitted_in_a_namespace);
                }
            }
            else
            {
                // export * from "foo"
                // export * as ns from "foo";
                var moduleSymbol = resolveExternalModuleName(node, exportDecl.ModuleSpecifier, false, getTypeFromImportAttributes(AstUtil.GetImportAttributes(node)));
                if (moduleSymbol != null && hasExportAssignmentSymbol(moduleSymbol))
                {
                    error(exportDecl.ModuleSpecifier, Diagnostics.Module_0_uses_export_and_cannot_be_used_with_export_Asterisk, symbolToString(moduleSymbol));
                }
                else if (exportDecl.ExportClause != null)
                {
                    checkAliasSymbol(exportDecl.ExportClause);
                    checkModuleExportName(exportDecl.ExportClause.Name(), true /*allowStringLiteral*/);
                }
                if (program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.CommonJS)
                {
                    if (node.AsExportDeclaration().ExportClause != null)
                    {
                        // export * as ns from "foo";
                        checkExternalEmitHelpers(node, ExternalEmitHelpers.ImportStar);
                    }
                    else
                    {
                        // export * from "foo"
                        checkExternalEmitHelpers(node, ExternalEmitHelpers.ExportStar);
                    }
                }
            }
        }
        checkImportAttributes(node);
    }

    internal void checkExternalModuleNameInGlobalScope(Node node)
    {
        if (getEnclosingContainer(node).Kind != Kind.SourceFile || (AstUtil.IsImportDeclarationOrJSImportDeclaration(node) && node.ImportClause() == null))
        {
            return;
        }
        var moduleName = AstUtil.GetExternalModuleName(node);
        if (moduleName != null)
        {
            Node attributes = null;
            if (AstUtil.HasImportAttributes(node))
            {
                attributes = AstUtil.GetImportAttributes(node);
            }
            var importAttributesType = getTypeFromImportAttributes(attributes);
            resolveExternalModuleName(node, moduleName, false, importAttributesType);
        }
    }

    internal void checkExportSpecifier(Node node)
    {
        checkAliasSymbol(node);
        var hasModuleSpecifier = node.Parent.Parent.ModuleSpecifier() != null;
        checkModuleExportName(node.PropertyName(), hasModuleSpecifier);
        checkModuleExportName(node.Name(), true /*allowStringLiteral*/);

        if (!hasModuleSpecifier)
        {
            var exportedName = node.PropertyNameOrName();
            if (exportedName.Kind == Kind.StringLiteral)
            {
                return; // Skip for invalid syntax like this: export { "x" }
            }
            // find immediate value referenced by exported name (SymbolFlags.Alias is set so we don't chase down aliases)
            var symbol = resolveName(exportedName, exportedName.Text(), SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Alias, null /*nameNotFoundMessage*/, true /*isUse*/, false);
            if (symbol != null && (symbol == undefinedSymbol || symbol == globalThisSymbol || symbol.Declarations() != null && AstUtil.IsGlobalSourceFile(AstUtil.GetDeclarationContainer(symbol.Declarations()[0]))))
            {
                error(exportedName, Diagnostics.Cannot_export_0_Only_local_declarations_can_be_exported_from_a_module, exportedName.Text());
            }
            else
            {
                markLinkedReferences(node, ReferenceHint.ExportSpecifier, null /*propSymbol*/, null /*parentType*/);
            }
        }
        else if (program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.CommonJS &&
            AstUtil.ModuleExportNameIsDefault(node.PropertyNameOrName()))
        {
            checkExternalEmitHelpers(node, ExternalEmitHelpers.ImportDefault);
        }
    }

    internal void checkExportAssignment(Node node)
    {
        var isExportEquals = node.AsExportAssignment().IsExportEquals;
        // Always check the exported expression so its identifiers are resolved even when the
        // export assignment is misplaced (grammar error), keeping diagnostics stable
        // regardless of traversal order.
        var exprType = checkExpressionCached(node.Expression());
        var illegalContextMessage = CoreUtil.IfElse(isExportEquals,
            Diagnostics.An_export_assignment_must_be_at_the_top_level_of_a_file_or_module_declaration,
            Diagnostics.A_default_export_must_be_at_the_top_level_of_a_file_or_module_declaration);
        if (checkGrammarModuleElementContext(node, illegalContextMessage))
        {
            return; // If we hit an export assignment in an illegal context, just bail out to avoid cascading errors.
        }
        if (shouldCheckErasableSyntax(node) && node.AsExportAssignment().IsExportEquals && (node.Flags & NodeFlags.Ambient) == 0)
        {
            error(node, Diagnostics.This_syntax_is_not_allowed_when_erasableSyntaxOnly_is_enabled);
        }
        if (isContainedByNamespace(node))
        {
            // TODO(danielr): should these be grammar errors?
            if (isExportEquals)
            {
                error(node, Diagnostics.An_export_assignment_cannot_be_used_in_a_namespace);
            }
            else
            {
                error(node, Diagnostics.A_default_export_can_only_be_used_in_an_ECMAScript_style_module);
            }
            return;
        }
        if (!checkGrammarModifiers(node) && AstUtil.IsExportAssignment(node) && node.AsExportAssignment().Modifiers() != null)
        {
            grammarErrorOnFirstToken(node, Diagnostics.An_export_assignment_cannot_have_modifiers);
        }
        var isIllegalExportDefaultInCJS = !isExportEquals && (node.Flags & NodeFlags.Ambient) == 0 && compilerOptions.VerbatimModuleSyntax.IsTrue() && program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.CommonJS;
        if (AstUtil.IsIdentifier(node.Expression()))
        {
            var id = node.Expression();
            var sym = getExportSymbolOfValueSymbolIfExported(resolveEntityName(id, SymbolFlags.All, true /*ignoreErrors*/, true /*dontResolveAlias*/, node));
            if (sym != null)
            {
                markLinkedReferences(node, ReferenceHint.ExportAssignment, null, null);
                var typeOnlyDeclaration = getTypeOnlyAliasDeclarationEx(sym, SymbolFlags.Value);
                // If not a value, we're interpreting the identifier as a type export, along the lines of (`export { Id as default }`)
                if ((getSymbolFlags(sym) & SymbolFlags.Value) != 0)
                {
                    // However if it is a value, we need to check it's being used correctly
                    if (!isIllegalExportDefaultInCJS && (node.Flags & NodeFlags.Ambient) == 0 && compilerOptions.VerbatimModuleSyntax.IsTrue() && typeOnlyDeclaration != null)
                    {
                        var message = CoreUtil.IfElse(isExportEquals,
                            Diagnostics.An_export_declaration_must_reference_a_real_value_when_verbatimModuleSyntax_is_enabled_but_0_resolves_to_a_type_only_declaration,
                            Diagnostics.An_export_default_must_reference_a_real_value_when_verbatimModuleSyntax_is_enabled_but_0_resolves_to_a_type_only_declaration);
                        error(id, message, id.Text());
                    }
                }
                else if (!isIllegalExportDefaultInCJS && (node.Flags & NodeFlags.Ambient) == 0 && compilerOptions.VerbatimModuleSyntax.IsTrue())
                {
                    var message = CoreUtil.IfElse(isExportEquals,
                        Diagnostics.An_export_declaration_must_reference_a_value_when_verbatimModuleSyntax_is_enabled_but_0_only_refers_to_a_type,
                        Diagnostics.An_export_default_must_reference_a_value_when_verbatimModuleSyntax_is_enabled_but_0_only_refers_to_a_type);
                    error(id, message, id.Text());
                }
                if (!isIllegalExportDefaultInCJS && (node.Flags & NodeFlags.Ambient) == 0 && compilerOptions.GetIsolatedModules() && (sym.Flags() & SymbolFlags.Value) == 0)
                {
                    var nonLocalMeanings = getSymbolFlagsEx(sym, false /*excludeTypeOnlyMeanings*/, true /*excludeLocalMeanings*/);
                    if ((sym.Flags() & SymbolFlags.Alias) != 0 && (nonLocalMeanings & SymbolFlags.Type) != 0 && (nonLocalMeanings & SymbolFlags.Value) == 0 && (typeOnlyDeclaration == null || AstUtil.GetSourceFileOfNode(typeOnlyDeclaration) != AstUtil.GetSourceFileOfNode(node)))
                    {
                        // import { SomeType } from "./someModule";
                        // export default SomeType; OR
                        // export = SomeType;
                        var message = CoreUtil.IfElse(isExportEquals,
                            Diagnostics.X_0_resolves_to_a_type_and_must_be_marked_type_only_in_this_file_before_re_exporting_when_1_is_enabled_Consider_using_import_type_where_0_is_imported,
                            Diagnostics.X_0_resolves_to_a_type_and_must_be_marked_type_only_in_this_file_before_re_exporting_when_1_is_enabled_Consider_using_export_type_0_as_default);
                        error(id, message, id.Text(), getIsolatedModulesLikeFlagName());
                    }
                    else if (typeOnlyDeclaration != null && AstUtil.GetSourceFileOfNode(typeOnlyDeclaration) != AstUtil.GetSourceFileOfNode(node))
                    {
                        // import { SomeTypeOnlyValue } from "./someModule";
                        // export default SomeTypeOnlyValue; OR
                        // export = SomeTypeOnlyValue;
                        var message = CoreUtil.IfElse(isExportEquals,
                            Diagnostics.X_0_resolves_to_a_type_only_declaration_and_must_be_marked_type_only_in_this_file_before_re_exporting_when_1_is_enabled_Consider_using_import_type_where_0_is_imported,
                            Diagnostics.X_0_resolves_to_a_type_only_declaration_and_must_be_marked_type_only_in_this_file_before_re_exporting_when_1_is_enabled_Consider_using_export_type_0_as_default);
                        addTypeOnlyDeclarationRelatedInfo(error(id, message, id.Text(), getIsolatedModulesLikeFlagName()), typeOnlyDeclaration, id.Text());
                    }
                }
            }
        }
        if (isIllegalExportDefaultInCJS)
        {
            error(node, getVerbatimModuleSyntaxErrorMessage(node));
        }
        var container = node.Parent;
        if (!AstUtil.IsSourceFile(container))
        {
            container = container.Parent;
        }
        checkExternalModuleExports(container);
        var typeNode = node.Type();
        if (typeNode != null && node.Kind == Kind.ExportAssignment)
        {
            var t = getTypeFromTypeNode(typeNode);
            checkTypeAssignableToAndOptionallyElaborate(exprType, t, node.Expression(), node.Expression(), null /*headMessage*/, null);
        }
        if ((node.Flags & NodeFlags.Ambient) != 0 && !AstUtil.IsEntityNameExpression(node.Expression()))
        {
            grammarErrorOnNode(node.Expression(), Diagnostics.The_expression_of_an_export_assignment_must_be_an_identifier_or_qualified_name_in_an_ambient_context);
        }
        if (isExportEquals)
        {
            // Forbid export= in esm implementation files, and esm mode declaration files
            if (moduleKind >= ModuleKind.ES2015 && moduleKind != ModuleKind.Preserve && (((node.Flags & NodeFlags.Ambient) != 0 && program.GetImpliedNodeFormatForEmit(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.ESNext) || ((node.Flags & NodeFlags.Ambient) == 0 && program.GetImpliedNodeFormatForEmit(AstUtil.GetSourceFileOfNode(node)) != ModuleKind.CommonJS)))
            {
                // export assignment is not supported in es6 modules
                grammarErrorOnNode(node, Diagnostics.Export_assignment_cannot_be_used_when_targeting_ECMAScript_modules_Consider_using_export_default_or_another_module_format_instead);
            }
            else if (moduleKind == ModuleKind.System && (node.Flags & NodeFlags.Ambient) == 0)
            {
                // system modules does not support export assignment
                grammarErrorOnNode(node, Diagnostics.Export_assignment_is_not_supported_when_module_flag_is_system);
            }
        }
    }
    internal void checkExternalModuleExports(Node node)
    {
        var moduleSymbol = getSymbolOfDeclaration(node);
        ref var links = ref moduleSymbolLinks.Get(moduleSymbol);
        if (!links.exportsChecked)
        {
            var exportEqualsSymbol = moduleSymbol.Exports().Get(AstUtil.InternalSymbolNameExportEquals);
            // An export assignment is in error if (a) the module exports value members or (b) if the module exports type or
            // namespace members and the exported entity also exports type or namespace members.
            if (exportEqualsSymbol != null && (hasExportedMembersOfKind(moduleSymbol, SymbolFlags.Value) || hasShadowedNamespace(exportEqualsSymbol)))
            {
                var declaration = CoreUtil.OrElse(getDeclarationOfAliasSymbol(exportEqualsSymbol), exportEqualsSymbol.ValueDeclaration());
                if (declaration != null && !isTopLevelInExternalModuleAugmentation(declaration))
                {
                    error(declaration, Diagnostics.An_export_assignment_cannot_be_used_in_a_module_with_other_exported_elements);
                }
            }
            // Checks for export * conflicts
            foreach (var (id, symbol) in getExportsOfModule(moduleSymbol).All())
            {
                if (id == AstUtil.InternalSymbolNameExportStar)
                {
                    continue;
                }
                // ECMA262: 15.2.1.1 It is a Syntax Error if the ExportedNames of ModuleItemList contains any duplicate entries.
                // (TS Exceptions: namespaces, function overloads, enums, and interfaces)
                if ((symbol.Flags() & (SymbolFlags.Namespace | SymbolFlags.Enum)) != 0)
                {
                    continue;
                }
                var exportedDeclarationsCount = CoreUtil.CountWhere(symbol.Declarations(), d =>
                    isNotOverload(d) && !AstUtil.IsAccessor(d) && !AstUtil.IsInterfaceDeclaration(d));
                if ((symbol.Flags() & SymbolFlags.TypeAlias) != 0 && exportedDeclarationsCount <= 2)
                {
                    // it is legal to merge type alias with other values
                    // so count should be either 1 (just type alias) or 2 (type alias + merged value)
                    continue;
                }
                if (exportedDeclarationsCount > 1 && !CoreUtil.Every(symbol.Declarations(), n =>
                    AstUtil.GetAssignmentDeclarationKind(n) == JSDeclarationKind.ExportsProperty))
                {
                    foreach (var declaration in symbol.Declarations() ?? [])
                    {
                        if (isNotOverload(declaration))
                        {
                            error(declaration, Diagnostics.Cannot_redeclare_exported_variable_0, id);
                        }
                    }
                }
            }
            links.exportsChecked = true;
        }
    }

    internal bool hasExportedMembersOfKind(Symbol moduleSymbol, SymbolFlags kind)
    {
        foreach (var (_, symbol) in moduleSymbol.Exports().All())
        {
            if (symbol.Name() != AstUtil.InternalSymbolNameExportEquals && (getSymbolFlags(symbol) & kind) != 0)
            {
                return true;
            }
        }
        return false;
    }

    internal bool hasShadowedNamespace(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.NamespaceModule) != 0 && (symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            var target = resolveAlias(symbol);
            if ((target.Flags() & SymbolFlags.Namespace) != 0 && hasExportedMembersOfKind(target, SymbolFlags.Type | SymbolFlags.Namespace))
            {
                return true;
            }
        }
        return false;
    }

    internal void checkMissingDeclaration(Node node)
    {
        checkDecorators(node);
    }

    internal void checkVariableStatement(Node node)
    {
        var varStatement = node.AsVariableStatement();
        var declarationList = varStatement.DeclarationList;
        if (!checkGrammarModifiers(node) && !checkGrammarVariableDeclarationList(declarationList.AsVariableDeclarationList()))
        {
            checkGrammarForDisallowedBlockScopedVariableStatement(varStatement);
        }
        checkVariableDeclarationList(declarationList);
    }

    internal void checkVariableDeclarationList(Node node)
    {
        var blockScopeKind = AstUtil.GetCombinedNodeFlags(node) & NodeFlags.BlockScoped;
        if ((blockScopeKind == NodeFlags.Using || blockScopeKind == NodeFlags.AwaitUsing) && languageVersion < LanguageFeatureMinimumTarget.UsingAndAwaitUsing)
        {
            checkExternalEmitHelpers(node, ExternalEmitHelpers.AddDisposableResourceAndDisposeResources);
        }
        checkSourceElements(node.AsVariableDeclarationList().Declarations.Nodes);
    }

    internal void checkVariableDeclaration(Node node)
    {
        Action pop = null;
        var tr = tracer;
        if (tr != null)
        {
            pop = tr.Push(Phase.Check, "checkVariableDeclaration", new Dictionary<string, object> { ["kind"] = node.Kind, ["pos"] = CheckerUtil.traceOffset(node, node.Pos()), ["end"] = CheckerUtil.traceOffset(node, node.End()), ["path"] = AstUtil.GetSourceFileOfNode(node).FileName() }, false);
        }
        try
        {
            checkGrammarVariableDeclaration(node.AsVariableDeclaration());
            checkVariableLikeDeclaration(node);
        }
        finally
        {
            pop?.Invoke();
        }
    }

    // Check variable, parameter, or property declaration
    internal void checkVariableLikeDeclaration(Node node)
    {
        checkDecorators(node);
        var name = node.Name();
        if (name == null)
        {
            return; // Missing array binding elements have no name
        }
        var typeNode = node.Type();
        var initializer = node.Initializer();
        if (!AstUtil.IsBindingElement(node))
        {
            checkSourceElement(typeNode);
        }
        // For a computed property, just check the initializer and exit
        // Do not use hasDynamicName here, because that returns false for well known symbols.
        // We want to perform checkComputedPropertyName for all computed properties, including
        // well known symbols.
        if (AstUtil.IsComputedPropertyName(name))
        {
            checkComputedPropertyName(name);
            if (initializer != null)
            {
                checkExpressionCached(initializer);
            }
        }
        if (AstUtil.IsBindingElement(node))
        {
            var propName = node.PropertyName();

            if (propName != null && AstUtil.IsPrivateIdentifier(propName))
            {
                grammarErrorOnNode(propName, Diagnostics.Private_identifiers_cannot_be_used_in_destructuring_patterns);
            }

            if (propName != null && AstUtil.IsIdentifier(node.Name()) && AstUtil.IsPartOfParameterDeclaration(node) && AstUtil.NodeIsMissing(AstUtil.GetContainingFunction(node).Body()))
            {
                // type F = ({a: string}) => void;
                //               ^^^^^^
                // variable renaming in function type notation is confusing,
                // so we forbid it even if noUnusedLocals is not enabled
                (renamedBindingElementsInTypes ??= new()).Add(node);
                // Still resolve the type like the end of this function does for every other declaration,
                // so implicit any errors are reported by checking instead of by whatever asks for the type later
                getTypeOfSymbol(getSymbolOfDeclaration(node));
                return;
            }
            if (AstUtil.IsObjectBindingPattern(node.Parent) && hasDotDotDotToken(node) && languageVersion < LanguageFeatureMinimumTarget.ObjectSpreadRest)
            {
                checkExternalEmitHelpers(node, ExternalEmitHelpers.Rest);
            }
            // check computed properties inside property names of binding elements
            if (propName != null && AstUtil.IsComputedPropertyName(propName))
            {
                checkComputedPropertyName(propName);
            }
            // check private/protected variable access
            var parent = node.Parent.Parent;
            var parentCheckMode = CoreUtil.IfElse(hasDotDotDotToken(node), CheckMode.RestBindingElement, CheckMode.Normal);
            var parentType = getTypeForBindingElementParent(parent, parentCheckMode);
            var propNameName = node.PropertyNameOrName();
            if (parentType != null && !AstUtil.IsBindingPattern(propNameName))
            {
                var exprType = getLiteralTypeFromPropertyName(propNameName);
                if (isTypeUsableAsPropertyName(exprType))
                {
                    var nameText = getPropertyNameFromType(exprType);
                    var property = getPropertyOfType(parentType, nameText);
                    if (property != null)
                    {
                        markPropertyAsReferenced(property, null /*nodeForCheckWriteOnly*/, false /*isSelfTypeAccess*/);
                        // A destructuring is never a write-only reference.
                        checkPropertyAccessibility(node, parent.Initializer() != null && parent.Initializer().Kind == Kind.SuperKeyword, false /*writing*/, parentType, property);
                    }
                }
            }
        }
        // For a binding pattern, check contained binding elements
        if (AstUtil.IsBindingPattern(name))
        {
            checkSourceElements(name.Elements());
        }
        // For a parameter declaration with an initializer, error and exit if the containing function doesn't have a body
        if (initializer != null && AstUtil.IsPartOfParameterDeclaration(node) && AstUtil.NodeIsMissing(AstUtil.GetContainingFunction(node).Body()))
        {
            error(node, Diagnostics.A_parameter_initializer_is_only_allowed_in_a_function_or_constructor_implementation);
            return;
        }
        // For a binding pattern, validate the initializer and exit
        if (AstUtil.IsBindingPattern(name))
        {
            if (isInAmbientOrTypeNode(node))
            {
                return;
            }
            var needCheckInitializer = initializer != null && node.Parent.Parent.Kind != Kind.ForInStatement;
            var needCheckWidenedType = !CoreUtil.Some(name.Elements(), n => n.Name() != null);
            if (needCheckInitializer || needCheckWidenedType)
            {
                // Don't validate for-in initializer as it is already an error
                var widenedType = getWidenedTypeForVariableLikeDeclaration(node, false /*reportErrors*/);
                if (needCheckInitializer)
                {
                    var initializerType = checkExpressionCached(initializer);
                    if (strictNullChecks && needCheckWidenedType)
                    {
                        checkNonNullNonVoidType(initializerType, node);
                    }
                    else
                    {
                        checkTypeAssignableToAndOptionallyElaborate(initializerType, getWidenedTypeForVariableLikeDeclaration(node, false), node, initializer, null, null);
                    }
                }
                // check the binding pattern with empty elements
                if (needCheckWidenedType)
                {
                    if (AstUtil.IsArrayBindingPattern(name))
                    {
                        checkIteratedTypeOrElementType(IterationUse.Destructuring, widenedType, undefinedType, node);
                    }
                    else if (strictNullChecks)
                    {
                        checkNonNullNonVoidType(widenedType, node);
                    }
                }
            }
            return;
        }
        // For a commonjs `const x = require`, validate the alias and exit
        var symbol = getSymbolOfDeclaration(node);
        if ((symbol.Flags() & SymbolFlags.Alias) != 0 && AstUtil.IsVariableDeclarationInitializedToRequire(node))
        {
            checkAliasSymbol(node);
            return;
        }
        if (AstUtil.IsBigIntLiteral(name))
        {
            error(name, Diagnostics.A_bigint_literal_cannot_be_used_as_a_property_name);
        }
        var t = convertAutoToAny(getTypeOfSymbol(symbol));
        if (node == symbol.ValueDeclaration())
        {
            // Node is the primary declaration of the symbol, just validate the initializer
            // Don't validate for-in initializer as it is already an error
            if (initializer != null && !AstUtil.IsForInStatement(node.Parent.Parent))
            {
                var initializerType = checkExpressionCached(initializer);
                checkTypeAssignableToAndOptionallyElaborate(initializerType, t, node, initializer, null /*headMessage*/, null);
                var blockScopeKind = getCombinedNodeFlagsCached(node) & NodeFlags.BlockScoped;
                if (blockScopeKind == NodeFlags.AwaitUsing)
                {
                    var globalAsyncDisposableType = getGlobalAsyncDisposableType();
                    var globalDisposableType = getGlobalDisposableType();
                    if (globalAsyncDisposableType != emptyObjectType && globalDisposableType != emptyObjectType)
                    {
                        var optionalDisposableType = getUnionType([globalAsyncDisposableType, globalDisposableType, nullType, undefinedType]);
                        checkTypeAssignableTo(widenTypeForVariableLikeDeclaration(initializerType, node, false), optionalDisposableType, initializer,
                            Diagnostics.The_initializer_of_an_await_using_declaration_must_be_either_an_object_with_a_Symbol_asyncDispose_or_Symbol_dispose_method_or_be_null_or_undefined);
                    }
                }
                else if (blockScopeKind == NodeFlags.Using)
                {
                    var globalDisposableType = getGlobalDisposableType();
                    if (globalDisposableType != emptyObjectType)
                    {
                        var optionalDisposableType = getUnionType([globalDisposableType, nullType, undefinedType]);
                        var widenedInitializerType = widenTypeForVariableLikeDeclaration(initializerType, node, false);
                        var diags = new List<Diagnostic>();
                        if (!checkTypeAssignableToEx(widenedInitializerType, optionalDisposableType, initializer,
                            Diagnostics.The_initializer_of_a_using_declaration_must_be_either_an_object_with_a_Symbol_dispose_method_or_be_null_or_undefined, diags))
                        {
                            var globalAsyncDisposableType = getGlobalAsyncDisposableType();
                            var optionalAsyncDisposableType = getUnionType([globalAsyncDisposableType, nullType, undefinedType]);
                            if (globalAsyncDisposableType != emptyObjectType && isTypeAssignableTo(widenedInitializerType, optionalAsyncDisposableType))
                            {
                                diags[0].AddMessageChain(AstUtil.NewDiagnosticChain(null, Diagnostics.This_initializer_has_a_Symbol_asyncDispose_method_Did_you_mean_to_use_await_using));
                            }
                            addDiagnostic(diags[0]);
                        }
                    }
                }
            }
            if (len(symbol.Declarations()) > 1)
            {
                if (CoreUtil.Some(symbol.Declarations(), (c: this, node), static (st, d) => d != st.node && AstUtil.IsVariableLike(d) && !st.c.areDeclarationFlagsIdentical(d, st.node)))
                {
                    error(name, Diagnostics.All_declarations_of_0_must_have_identical_modifiers, ScannerUtil.DeclarationNameToString(name));
                }
            }
        }
        else
        {
            // Node is a secondary declaration, check that type is identical to primary declaration and check that
            // initializer is consistent with type associated with the node
            var declarationType = convertAutoToAny(getWidenedTypeForVariableLikeDeclaration(node, false));
            if (!isErrorType(t) && !isErrorType(declarationType) && !isTypeIdenticalTo(t, declarationType) && (symbol.Flags() & SymbolFlags.Assignment) == 0)
            {
                errorNextVariableOrPropertyDeclarationMustHaveSameType(symbol.ValueDeclaration(), t, node, declarationType);
            }
            if (initializer != null)
            {
                checkTypeAssignableToAndOptionallyElaborate(checkExpressionCached(initializer), declarationType, node, initializer, null /*headMessage*/, null);
            }
            if (symbol.ValueDeclaration() != null && !areDeclarationFlagsIdentical(node, symbol.ValueDeclaration()))
            {
                error(name, Diagnostics.All_declarations_of_0_must_have_identical_modifiers, ScannerUtil.DeclarationNameToString(name));
            }
        }
        if (!AstUtil.IsPropertyDeclaration(node) && !AstUtil.IsPropertySignatureDeclaration(node))
        {
            // We know we don't have a binding pattern or computed name here
            checkExportsOnMergedDeclarations(node);
            if (AstUtil.IsVariableDeclaration(node) || AstUtil.IsBindingElement(node))
            {
                checkVarDeclaredNamesNotShadowed(node);
            }
            checkCollisionsForDeclarationName(node, node.Name());
        }
    }

    internal void errorNextVariableOrPropertyDeclarationMustHaveSameType(Node firstDeclaration, Type firstType, Node nextDeclaration, Type nextType)
    {
        var nextDeclarationName = AstUtil.GetNameOfDeclaration(nextDeclaration);
        var message = CoreUtil.IfElse(AstUtil.IsPropertyDeclaration(nextDeclaration) || AstUtil.IsPropertySignatureDeclaration(nextDeclaration),
            Diagnostics.Subsequent_property_declarations_must_have_the_same_type_Property_0_must_be_of_type_1_but_here_has_type_2,
            Diagnostics.Subsequent_variable_declarations_must_have_the_same_type_Variable_0_must_be_of_type_1_but_here_has_type_2);
        var declName = ScannerUtil.DeclarationNameToString(nextDeclarationName);
        var err = error(nextDeclarationName, message, declName, TypeToString(firstType), TypeToString(nextType));
        if (firstDeclaration != null)
        {
            err.AddRelatedInfo(createDiagnosticForNode(firstDeclaration, Diagnostics.X_0_was_also_declared_here, declName));
        }
    }

    internal void checkVarDeclaredNamesNotShadowed(Node node)
    {
        // - ScriptBody : StatementList
        // It is a Syntax Error if any element of the LexicallyDeclaredNames of StatementList
        // also occurs in the VarDeclaredNames of StatementList.

        // - Block : { StatementList }
        // It is a Syntax Error if any element of the LexicallyDeclaredNames of StatementList
        // also occurs in the VarDeclaredNames of StatementList.

        // Variable declarations are hoisted to the top of their function scope. They can shadow
        // block scoped declarations, which bind tighter. this will not be flagged as duplicate definition
        // by the binder as the declaration scope is different.
        // A non-initialized declaration is a no-op as the block declaration will resolve before the var
        // declaration. the problem is if the declaration has an initializer. this will act as a write to the
        // block declared value. this is fine for let, but not const.
        // Only consider declarations with initializers, uninitialized const declarations will not
        // step on a let/const variable.
        // Do not consider const and const declarations, as duplicate block-scoped declarations
        // are handled by the binder.
        // We are only looking for const declarations that step on let\const declarations from a
        // different scope. e.g.:
        //      {
        //          const x = 0; // localDeclarationSymbol obtained after name resolution will correspond to this declaration
        //          const x = 0; // symbol for this declaration will be 'symbol'
        //      }

        // skip block-scoped variables and parameters
        if ((getCombinedNodeFlagsCached(node) & NodeFlags.BlockScoped) != 0 || AstUtil.IsPartOfParameterDeclaration(node))
        {
            return;
        }
        // NOTE: in ES6 spec initializer is required in variable declarations where name is binding pattern
        // so we'll always treat binding elements as initialized
        var symbol = getSymbolOfDeclaration(node);
        var name = node.Name();
        if ((symbol.Flags() & SymbolFlags.FunctionScopedVariable) != 0)
        {
            if (!AstUtil.IsIdentifier(name))
            {
                throw new InvalidOperationException("Identifier expected");
            }
            var localDeclarationSymbol = resolveName(node, name.Text(), SymbolFlags.Variable, null /*nameNotFoundMessage*/, false /*isUse*/, false);
            if (localDeclarationSymbol != null && localDeclarationSymbol != symbol && (localDeclarationSymbol.Flags() & SymbolFlags.BlockScopedVariable) != 0)
            {
                if ((getDeclarationNodeFlagsFromSymbol(localDeclarationSymbol) & NodeFlags.BlockScoped) != 0)
                {
                    var varDeclList = AstUtil.FindAncestorKind(localDeclarationSymbol.ValueDeclaration(), Kind.VariableDeclarationList);
                    Node container = null;
                    if (AstUtil.IsVariableStatement(varDeclList.Parent) && varDeclList.Parent.Parent != null)
                    {
                        container = varDeclList.Parent.Parent;
                    }
                    // names of block-scoped and function scoped variables can collide only
                    // if block scoped variable is defined in the function\module\source file scope (because of variable hoisting)
                    var namesShareScope = container != null && (AstUtil.IsBlock(container) && AstUtil.IsFunctionLike(container.Parent) ||
                        AstUtil.IsModuleBlock(container) || AstUtil.IsModuleDeclaration(container) || AstUtil.IsSourceFile(container));
                    // here we know that function scoped variable is "shadowed" by block scoped one
                    // a var declaration can't hoist past a lexical declaration and it results in a SyntaxError at runtime
                    if (!namesShareScope)
                    {
                        var localName = symbolToString(localDeclarationSymbol);
                        error(node, Diagnostics.Cannot_initialize_outer_scoped_variable_0_in_the_same_scope_as_block_scoped_declaration_1, localName, localName);
                    }
                }
            }
        }
    }

    internal void checkDecorators(Node node)
    {
        // skip this check for nodes that cannot have decorators. These should have already had an error reported by
        // checkGrammarModifiers.
        if (!AstUtil.CanHaveDecorators(node) || !AstUtil.HasDecorators(node) || !AstUtil.NodeCanBeDecorated(legacyDecorators, node, node.Parent, node.Parent.Parent))
        {
            return;
        }
        var firstDecorator = CoreUtil.Find(node.ModifierNodes(), AstUtil.IsDecorator);
        if (firstDecorator == null)
        {
            return;
        }
        if (legacyDecorators)
        {
            checkExternalEmitHelpers(firstDecorator, ExternalEmitHelpers.Decorate);
            if (AstUtil.IsParameterDeclaration(node))
            {
                checkExternalEmitHelpers(firstDecorator, ExternalEmitHelpers.Param);
            }
        }
        else if (languageVersion < LanguageFeatureMinimumTarget.ClassAndClassElementDecorators)
        {
            checkExternalEmitHelpers(firstDecorator, ExternalEmitHelpers.ESDecorateAndRunInitializers);
            if (AstUtil.IsClassDeclaration(node))
            {
                if (node.Name() == null || getFirstTransformableStaticClassElement(node) != null)
                {
                    checkExternalEmitHelpers(firstDecorator, ExternalEmitHelpers.SetFunctionName);
                }
            }
            else if (!AstUtil.IsClassExpression(node))
            {
                var name = node.Name();
                if (AstUtil.IsPrivateIdentifier(name) && (AstUtil.IsMethodDeclaration(node) || AstUtil.IsAccessor(node) || AstUtil.IsAutoAccessorPropertyDeclaration(node)))
                {
                    checkExternalEmitHelpers(firstDecorator, ExternalEmitHelpers.SetFunctionName);
                }
                if (AstUtil.IsComputedPropertyName(name))
                {
                    checkExternalEmitHelpers(firstDecorator, ExternalEmitHelpers.PropKey);
                }
            }
        }
        markLinkedReferences(node, ReferenceHint.Decorator, null, null);
        foreach (var modifier in node.ModifierNodes() ?? [])
        {
            if (AstUtil.IsDecorator(modifier))
            {
                checkDecorator(modifier);
            }
        }
    }

    internal void checkDecorator(Node node)
    {
        checkGrammarDecorator(node.AsDecorator());
        var signature = getResolvedSignature(node, null, CheckMode.Normal);
        checkDeprecatedSignature(signature, node);
        var returnType = getReturnTypeOfSignature(signature);
        if ((returnType.flags & TypeFlags.Any) != 0)
        {
            return;
        }
        // if we fail to get a signature and return type here, we will have already reported a grammar error in `checkDecorators`.
        var decoratorSignature = getDecoratorCallSignature(node);
        if (decoratorSignature == null || decoratorSignature.resolvedReturnType == null)
        {
            return;
        }
        Message headMessage;
        var expectedReturnType = decoratorSignature.resolvedReturnType;
        switch (node.Parent.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                headMessage = Diagnostics.Decorator_function_return_type_0_is_not_assignable_to_type_1;
                break;
            case Kind.PropertyDeclaration:
                if (!legacyDecorators)
                {
                    headMessage = Diagnostics.Decorator_function_return_type_0_is_not_assignable_to_type_1;
                    break;
                }
                goto case Kind.Parameter;
            case Kind.Parameter:
                headMessage = Diagnostics.Decorator_function_return_type_is_0_but_is_expected_to_be_void_or_any;
                break;
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                headMessage = Diagnostics.Decorator_function_return_type_0_is_not_assignable_to_type_1;
                break;
            default:
                throw new InvalidOperationException("Unhandled case in checkDecorator");
        }
        checkTypeAssignableTo(returnType, expectedReturnType, node.Expression(), headMessage);
    }

    internal Type checkIteratedTypeOrElementType(IterationUse use, Type inputType, Type sentType, Node errorNode)
    {
        if (IsTypeAny(inputType))
        {
            return inputType;
        }
        var t = getIteratedTypeOrElementType(use, inputType, sentType, errorNode, true /*checkAssignability*/);
        if (t != null)
        {
            return t;
        }
        return anyType;
    }

    internal Type getIteratedTypeOrElementType(IterationUse use, Type inputType, Type sentType, Node errorNode, bool checkAssignability)
    {
        var allowAsyncIterables = (use & IterationUse.AllowsAsyncIterablesFlag) != 0;
        if (inputType == neverType)
        {
            if (errorNode != null)
            {
                reportTypeNotIterableError(errorNode, inputType, allowAsyncIterables);
            }
            return null;
        }
        var iterableExists = getGlobalIterableType() != emptyGenericType;
        var possibleOutOfBounds = compilerOptions.NoUncheckedIndexedAccess == Tristate.TSTrue && (use & IterationUse.PossiblyOutOfBounds) != 0;
        if (iterableExists || allowAsyncIterables)
        {
            var iterationTypes = getIterationTypesOfIterable(inputType, use, CoreUtil.IfElse(iterableExists, errorNode, null));
            if (checkAssignability)
            {
                if (iterationTypes.nextType != null)
                {
                    Message diagnostic = null;
                    if ((use & IterationUse.ForOfFlag) != 0)
                    {
                        diagnostic = Diagnostics.Cannot_iterate_value_because_the_next_method_of_its_iterator_expects_type_1_but_for_of_will_always_send_0;
                    }
                    else if ((use & IterationUse.SpreadFlag) != 0)
                    {
                        diagnostic = Diagnostics.Cannot_iterate_value_because_the_next_method_of_its_iterator_expects_type_1_but_array_spread_will_always_send_0;
                    }
                    else if ((use & IterationUse.DestructuringFlag) != 0)
                    {
                        diagnostic = Diagnostics.Cannot_iterate_value_because_the_next_method_of_its_iterator_expects_type_1_but_array_destructuring_will_always_send_0;
                    }
                    else if ((use & IterationUse.YieldStarFlag) != 0)
                    {
                        diagnostic = Diagnostics.Cannot_delegate_iteration_to_value_because_the_next_method_of_its_iterator_expects_type_1_but_the_containing_generator_will_always_send_0;
                    }
                    if (diagnostic != null)
                    {
                        checkTypeAssignableTo(sentType, iterationTypes.nextType, errorNode, diagnostic);
                    }
                }
            }
            if (iterationTypes.yieldType != null || iterableExists)
            {
                if (iterationTypes.yieldType == null)
                {
                    return null;
                }
                if (possibleOutOfBounds)
                {
                    return includeUndefinedInIndexSignature(iterationTypes.yieldType);
                }
                return iterationTypes.yieldType;
            }
        }
        var arrayType = inputType;
        var hasStringConstituent = false;
        // If strings are permitted, remove any string-like constituents from the array type.
        // This allows us to find other non-string element types from an array unioned with
        // a string.
        if ((use & IterationUse.AllowsStringInputFlag) != 0)
        {
            if ((arrayType.flags & TypeFlags.Union) != 0)
            {
                // After we remove all types that are StringLike, we will know if there was a string constituent
                // based on whether the result of filter is a new array.
                var arrayTypes = inputType.Types();
                var filteredTypes = CoreUtil.Filter(arrayTypes, t => (t.flags & TypeFlags.StringLike) == 0);
                if (!CoreUtil.Same(filteredTypes, arrayTypes))
                {
                    arrayType = getUnionTypeEx(filteredTypes, UnionReduction.Subtype, null, null);
                }
            }
            else if ((arrayType.flags & TypeFlags.StringLike) != 0)
            {
                arrayType = neverType;
            }
            hasStringConstituent = arrayType != inputType;
            if (hasStringConstituent)
            {
                // Now that we've removed all the StringLike types, if no constituents remain, then the entire
                // arrayOrStringType was a string.
                if ((arrayType.flags & TypeFlags.Never) != 0)
                {
                    if (possibleOutOfBounds)
                    {
                        return includeUndefinedInIndexSignature(stringType);
                    }
                    return stringType;
                }
            }
        }
        if (!isArrayLikeType(arrayType))
        {
            if (errorNode != null)
            {
                // Which error we report depends on whether we allow strings or if there was a
                // string constituent. For example, if the input type is number | string, we
                // want to say that number is not an array type. But if the input was just
                // number and string input is allowed, we want to say that number is not an
                // array type or a string type.
                var allowsStrings = (use & IterationUse.AllowsStringInputFlag) != 0 && !hasStringConstituent;
                var (defaultDiagnostic, maybeMissingAwait) = getIterationDiagnosticDetails(use, inputType, allowsStrings);
                errorAndMaybeSuggestAwait(errorNode, maybeMissingAwait && getAwaitedTypeOfPromise(arrayType) != null, defaultDiagnostic, TypeToString(arrayType));
            }
            if (hasStringConstituent)
            {
                if (possibleOutOfBounds)
                {
                    return includeUndefinedInIndexSignature(stringType);
                }
                return stringType;
            }
            return null;
        }
        var arrayElementType = getIndexTypeOfType(arrayType, numberType);
        if (hasStringConstituent && arrayElementType != null)
        {
            // This is just an optimization for the case where arrayOrStringType is string | string[]
            if ((arrayElementType.flags & TypeFlags.StringLike) != 0 && compilerOptions.NoUncheckedIndexedAccess != Tristate.TSTrue)
            {
                return stringType;
            }
            if (possibleOutOfBounds)
            {
                return getUnionTypeEx([arrayElementType, stringType, undefinedType], UnionReduction.Subtype, null, null);
            }
            return getUnionTypeEx([arrayElementType, stringType], UnionReduction.Subtype, null, null);
        }
        if ((use & IterationUse.PossiblyOutOfBounds) != 0)
        {
            return includeUndefinedInIndexSignature(arrayElementType);
        }
        return arrayElementType;
    }

    // Gets the requested "iteration type" from a type that is either `Iterable`-like, `Iterator`-like,
    // `IterableIterator`-like, or `Generator`-like (for a non-async generator); or `AsyncIterable`-like,
    // `AsyncIterator`-like, `AsyncIterableIterator`-like, or `AsyncGenerator`-like (for an async generator).
    internal Type getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind typeKind, Type returnType, bool isAsyncGenerator)
    {
        if (IsTypeAny(returnType))
        {
            return null;
        }
        var iterationTypes = getIterationTypesOfGeneratorFunctionReturnType(returnType, isAsyncGenerator);
        return iterationTypes.getType(typeKind);
    }

    internal IterationTypes getIterationTypesOfGeneratorFunctionReturnType(Type t, bool isAsyncGenerator)
    {
        if (IsTypeAny(t))
        {
            return new IterationTypes { yieldType = anyType, returnType = anyType, nextType = anyType };
        }
        var use = CoreUtil.IfElse(isAsyncGenerator, IterationUse.AsyncGeneratorReturnType, IterationUse.GeneratorReturnType);
        var resolver = CoreUtil.IfElse(isAsyncGenerator, asyncIterationTypesResolver, syncIterationTypesResolver);
        var result = getIterationTypesOfIterable(t, use, null /*errorNode*/);
        if (result.hasTypes())
        {
            return result;
        }
        return getIterationTypesOfIterator(t, resolver, null /*errorNode*/, null /*diagnosticOutput*/);
    }

    // Gets the requested "iteration type" from an `Iterable`-like or `AsyncIterable`-like type.
    internal Type getIterationTypeOfIterable(IterationUse use, IterationTypeKind typeKind, Type inputType, Node errorNode)
    {
        if (IsTypeAny(inputType))
        {
            return null;
        }
        var iterationTypes = getIterationTypesOfIterable(inputType, use, errorNode);
        return iterationTypes.getType(typeKind);
    }

    // Gets the *yield*, *return*, and *next* types from an `Iterable`-like or `AsyncIterable`-like type.
    //
    // At every level that involves analyzing return types of signatures, we union the return types of all the signatures.
    //
    // Another thing to note is that at any step of this process, we could run into a dead end,
    // meaning either the property is missing, or we run into the anyType. If either of these things
    // happens, we return a default `IterationTypes{}` to signal that we could not find the iteration type.
    // If a property is missing, and the previous step did not result in `any`, then we also give an error
    // if the caller requested it. Then the caller can decide what to do in the case where there is no
    // iterated type.
    //
    // For a **for-of** statement, `yield*` (in a normal generator), spread, array
    // destructuring, or normal generator we will only ever look for a `[Symbol.iterator]()`
    // method.
    //
    // For an async generator we will only ever look at the `[Symbol.asyncIterator]()` method.
    //
    // For a **for-await-of** statement or a `yield*` in an async generator we will look for
    // the `[Symbol.asyncIterator]()` method first, and then the `[Symbol.iterator]()` method.
    internal IterationTypes getIterationTypesOfIterable(Type t, IterationUse use, Node errorNode)
    {
        t = getReducedType(t);
        if (IsTypeAny(t))
        {
            return new IterationTypes { yieldType = anyType, returnType = anyType, nextType = anyType };
        }
        var key = new IterationTypesKey { typeId = t.id, use = use & IterationUse.CacheFlags };
        // If we are reporting errors and encounter a cached `noIterationTypes`, we should ignore the cached value and continue as if nothing was cached.
        // In addition, we should not cache any new results for this call.
        var noCache = false;
        if (iterationTypesCache.TryGetValue(key, out var cached))
        {
            if (errorNode == null || cached.hasTypes())
            {
                return cached;
            }
            noCache = true;
        }
        var result = getIterationTypesOfIterableWorker(t, use, errorNode);
        if (!noCache)
        {
            iterationTypesCache[key] = result;
        }
        return result;
    }

    internal IterationTypes getIterationTypesOfIterableWorker(Type t, IterationUse use, Node errorNode)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            var allIterationTypes = new List<IterationTypes>(len(t.Types()));
            foreach (var constituent in t.Types() ?? [])
            {
                var iterationTypes = getIterationTypesOfIterableWorker(constituent, use, null);
                if (!iterationTypes.hasTypes())
                {
                    if (errorNode != null)
                    {
                        addDeferredDiagnostic(() =>
                        {
                            reportTypeNotIterableError(errorNode, t, (use & IterationUse.AllowsAsyncIterablesFlag) != 0);
                        });
                    }
                    return default;
                }
                allIterationTypes.Add(iterationTypes);
            }
            return combineIterationTypes(allIterationTypes.ToArray());
        }
        var diags = new List<Diagnostic>();
        if ((use & IterationUse.AllowsAsyncIterablesFlag) != 0)
        {
            var iterationTypes = getIterationTypesOfIterableFast(t, asyncIterationTypesResolver);
            if (iterationTypes.hasTypes())
            {
                if ((use & IterationUse.ForOfFlag) != 0)
                {
                    return getAsyncFromSyncIterationTypes(iterationTypes, errorNode);
                }
                return iterationTypes;
            }
            iterationTypes = getIterationTypesOfIterableSlow(t, asyncIterationTypesResolver, errorNode, diags);
            if (iterationTypes.hasTypes())
            {
                if (diags.Count != 0)
                {
                    foreach (var d in diags)
                    {
                        addDiagnostic(d);
                    }
                }
                return iterationTypes;
            }
        }
        if ((use & IterationUse.AllowsSyncIterablesFlag) != 0)
        {
            var iterationTypes = getIterationTypesOfIterableFast(t, syncIterationTypesResolver);
            if (iterationTypes.hasTypes())
            {
                if ((use & IterationUse.AllowsAsyncIterablesFlag) != 0)
                {
                    return getAsyncFromSyncIterationTypes(iterationTypes, errorNode);
                }
                return iterationTypes;
            }
            iterationTypes = getIterationTypesOfIterableSlow(t, syncIterationTypesResolver, errorNode, diags);
            if (iterationTypes.hasTypes())
            {
                if (diags.Count != 0)
                {
                    foreach (var d in diags)
                    {
                        addDiagnostic(d);
                    }
                }
                if ((use & IterationUse.AllowsAsyncIterablesFlag) != 0)
                {
                    return getAsyncFromSyncIterationTypes(iterationTypes, errorNode);
                }
                return iterationTypes;
            }
        }
        if (errorNode != null)
        {
            // We defer the diagnostic because TypeToString may attempt to resolve symbols that are already being
            // resolved, possibly causing circularities.
            addDeferredDiagnostic(() =>
            {
                var diagnostic = reportTypeNotIterableError(errorNode, t, (use & IterationUse.AllowsAsyncIterablesFlag) != 0);
                foreach (var d in diags)
                {
                    diagnostic.AddRelatedInfo(d);
                }
            });
        }
        return default;
    }

    internal IterationTypes getIterationTypesOfIterableFast(Type t, IterationTypesResolver r)
    {
        // As an optimization, if the type is an instantiation of the following global type, then
        // just grab its related type arguments:
        // - `Iterable<T, TReturn, TNext>` or `AsyncIterable<T, TReturn, TNext>`
        // - `IteratorObject<T, TReturn, TNext>` or `AsyncIteratorObject<T, TReturn, TNext>`
        // - `IterableIterator<T, TReturn, TNext>` or `AsyncIterableIterator<T, TReturn, TNext>`
        // - `Generator<T, TReturn, TNext>` or `AsyncGenerator<T, TReturn, TNext>`
        if (isReferenceToType(t, r.getGlobalIterableType()) ||
            isReferenceToType(t, r.getGlobalIteratorObjectType()) ||
            isReferenceToType(t, r.getGlobalIterableIteratorType()) ||
            isReferenceToType(t, r.getGlobalGeneratorType()))
        {
            var typeArguments = getTypeArguments(t);
            return r.getResolvedIterationTypes(typeArguments[0], typeArguments[1], typeArguments[2]);
        }
        // As an optimization, if the type is an instantiation of one of the following global types, then
        // just grab the related type argument:
        // - `ArrayIterator<T>`
        // - `MapIterator<T>`
        // - `SetIterator<T>`
        // - `StringIterator<T>`
        // - `ReadableStreamAsyncIterator<T>`
        if (isReferenceToSomeType(t, r.getGlobalBuiltinIteratorTypes()))
        {
            return r.getResolvedIterationTypes(getTypeArguments(t)[0], getBuiltinIteratorReturnType(), unknownType);
        }
        return default;
    }

    internal bool isReferenceToType(Type t, Type target) =>
        t != null && (t.objectFlags & ObjectFlags.Reference) != 0 && t.Target() == target;

    internal bool isReferenceToSomeType(Type t, Type[] targets) =>
        t != null && (t.objectFlags & ObjectFlags.Reference) != 0 && targets != null && Array.IndexOf(targets, t.Target()) >= 0;

    internal Type getBuiltinIteratorReturnType() =>
        CoreUtil.IfElse(strictBuiltinIteratorReturn, undefinedType, anyType);

    internal IterationTypes combineIterationTypes(IterationTypes[] iterationTypes)
    {
        return new IterationTypes
        {
            yieldType = getIterationTypeUnion(iterationTypes, t => t.yieldType),
            returnType = getIterationTypeUnion(iterationTypes, t => t.returnType),
            nextType = getIterationTypeUnion(iterationTypes, t => t.nextType),
        };
    }

    internal Type getIterationTypeUnion(IterationTypes[] iterationTypes, Func<IterationTypes, Type> f)
    {
        var types = CoreUtil.MapNonNil(iterationTypes, f);
        if (len(types) == 0)
        {
            return null;
        }
        return getUnionType(types.ToArray());
    }

    internal IterationTypes getAsyncFromSyncIterationTypes(IterationTypes iterationTypes, Node errorNode)
    {
        if (!iterationTypes.hasTypes() ||
            iterationTypes.yieldType == anyType && iterationTypes.returnType == anyType && iterationTypes.nextType == anyType)
        {
            return iterationTypes;
        }
        // if we're requesting diagnostics, report errors for a missing `Awaited<T>`.
        if (errorNode != null)
        {
            getGlobalAwaitedSymbol();
        }
        return new IterationTypes
        {
            yieldType = CoreUtil.OrElse(getAwaitedTypeEx(iterationTypes.yieldType, errorNode, null), anyType),
            returnType = CoreUtil.OrElse(getAwaitedTypeEx(iterationTypes.returnType, errorNode, null), anyType),
            nextType = iterationTypes.nextType,
        };
    }

    // Gets the *yield*, *return*, and *next* types of an `Iterable`-like or `AsyncIterable`-like
    // type from its members.
    //
    // If we successfully found the *yield*, *return*, and *next* types, an `IterationTypes` with non-nil
    // members is returned. Otherwise, a default `IterationTypes{}` is returned.
    //
    // NOTE: You probably don't want to call this directly and should be calling
    // `getIterationTypesOfIterable` instead.
    internal IterationTypes getIterationTypesOfIterableSlow(Type t, IterationTypesResolver r, Node errorNode, List<Diagnostic> diagnosticOutput)
    {
        var method = getPropertyOfType(t, getPropertyNameForKnownSymbolName(r.iteratorSymbolName));
        if (method != null && (method.Flags() & SymbolFlags.Optional) == 0)
        {
            var methodType = getTypeOfSymbol(method);
            if (IsTypeAny(methodType))
            {
                return new IterationTypes { yieldType = anyType, returnType = anyType, nextType = anyType };
            }
            var allSignatures = getSignaturesOfType(methodType, SignatureKind.Call);
            var validSignatures = CoreUtil.Filter(allSignatures, sig => getMinArgumentCount(sig) == 0);
            if (len(validSignatures) != 0)
            {
                var iteratorType = getIntersectionType(CoreUtil.Map(validSignatures, getReturnTypeOfSignature));
                return getIterationTypesOfIteratorWorker(iteratorType, r, errorNode, diagnosticOutput);
            }
            if (errorNode != null && len(allSignatures) != 0)
            {
                checkTypeAssignableToEx(t, r.getGlobalIterableTypeChecked(), errorNode, null, diagnosticOutput);
            }
        }
        return default;
    }

    // Gets the *yield*, *return*, and *next* types from an `Iterator`-like or `AsyncIterator`-like type.
    //
    // If we successfully found the *yield*, *return*, and *next* types, an `IterationTypes` with non-nil
    // members is returned. Otherwise, a default `IterationTypes{}` is returned.
    internal IterationTypes getIterationTypesOfIterator(Type t, IterationTypesResolver r, Node errorNode, List<Diagnostic> diagnosticOutput)
    {
        return getIterationTypesOfIteratorWorker(t, r, errorNode, diagnosticOutput);
    }

    // Gets the *yield*, *return*, and *next* types from an `Iterator`-like or `AsyncIterator`-like type.
    //
    // If we successfully found the *yield*, *return*, and *next* types, an `IterationTypes` with non-nil
    // members is returned. Otherwise, a default `IterationTypes{}` is returned.
    //
    // NOTE: You probably don't want to call this directly and should be calling `getIterationTypesOfIterator` instead.
    internal IterationTypes getIterationTypesOfIteratorWorker(Type t, IterationTypesResolver r, Node errorNode, List<Diagnostic> diagnosticOutput)
    {
        if (IsTypeAny(t))
        {
            return new IterationTypes { yieldType = anyType, returnType = anyType, nextType = anyType };
        }
        var iterationTypes = getIterationTypesOfIteratorFast(t, r);
        if (iterationTypes.hasTypes())
        {
            return iterationTypes;
        }
        return getIterationTypesOfIteratorSlow(t, r, errorNode, diagnosticOutput);
    }

    internal IterationTypes getIterationTypesOfIteratorFast(Type t, IterationTypesResolver r)
    {
        // As an optimization, if the type is an instantiation of the following global type, then
        // just grab its related type arguments:
        // - `Iterable<T, TReturn, TNext>` or `AsyncIterable<T, TReturn, TNext>`
        // - `IteratorObject<T, TReturn, TNext>` or `AsyncIteratorObject<T, TReturn, TNext>`
        // - `IterableIterator<T, TReturn, TNext>` or `AsyncIterableIterator<T, TReturn, TNext>`
        // - `Generator<T, TReturn, TNext>` or `AsyncGenerator<T, TReturn, TNext>`
        if (isReferenceToType(t, r.getGlobalIteratorType()) ||
            isReferenceToType(t, r.getGlobalIteratorObjectType()) ||
            isReferenceToType(t, r.getGlobalIterableIteratorType()) ||
            isReferenceToType(t, r.getGlobalGeneratorType()))
        {
            var typeArguments = getTypeArguments(t);
            return r.getResolvedIterationTypes(typeArguments[0], typeArguments[1], typeArguments[2]);
        }
        // As an optimization, if the type is an instantiation of one of the following global types, then
        // just grab the related type argument:
        // - `ArrayIterator<T>`
        // - `MapIterator<T>`
        // - `SetIterator<T>`
        // - `StringIterator<T>`
        // - `ReadableStreamAsyncIterator<T>`
        if (isReferenceToSomeType(t, r.getGlobalBuiltinIteratorTypes()))
        {
            return r.getResolvedIterationTypes(getTypeArguments(t)[0], getBuiltinIteratorReturnType(), unknownType);
        }
        return default;
    }

    internal IterationTypes getIterationTypesOfIteratorSlow(Type t, IterationTypesResolver r, Node errorNode, List<Diagnostic> diagnosticOutput)
    {
        return combineIterationTypes([
            getIterationTypesOfMethod(t, r, "next", errorNode, diagnosticOutput),
            getIterationTypesOfMethod(t, r, "return", errorNode, diagnosticOutput),
            getIterationTypesOfMethod(t, r, "throw", errorNode, diagnosticOutput),
        ]);
    }

    internal IterationTypes getIterationTypesOfMethod(Type t, IterationTypesResolver resolver, string methodName, Node errorNode, List<Diagnostic> diagnosticOutput)
    {
        var method = getPropertyOfType(t, methodName);
        // Ignore 'return' or 'throw' if they are missing.
        if (method == null && methodName != "next")
        {
            return default;
        }
        Type methodType = null;
        if (method != null && !(methodName == "next" && (method.Flags() & SymbolFlags.Optional) != 0))
        {
            if (methodName == "next")
            {
                methodType = getTypeOfSymbol(method);
            }
            else
            {
                methodType = getTypeWithFacts(getTypeOfSymbol(method), TypeFacts.NEUndefinedOrNull);
            }
        }
        if (IsTypeAny(methodType))
        {
            return new IterationTypes { yieldType = anyType, returnType = anyType, nextType = anyType };
        }
        // Both async and non-async iterators *must* have a `next` method.
        Signature[] methodSignatures = null;
        if (methodType != null)
        {
            methodSignatures = getSignaturesOfType(methodType, SignatureKind.Call);
        }
        if (len(methodSignatures) == 0)
        {
            if (errorNode != null)
            {
                var diagnostic = CoreUtil.IfElse(methodName == "next", resolver.mustHaveANextMethodDiagnostic, resolver.mustBeAMethodDiagnostic);
                reportDiagnostic(NewDiagnosticForNode(errorNode, diagnostic, methodName), diagnosticOutput);
            }
            return default;
        }
        // If the method signature comes exclusively from the global iterator or generator type,
        // create iteration types from its type arguments like `getIterationTypesOfIteratorFast`
        // does (so as to remove `undefined` from the next and return types). We arrive here when
        // a contextual type for a generator was not a direct reference to one of those global types,
        // but looking up `methodType` referred to one of them (and nothing else). E.g., in
        // `interface SpecialIterator extends Iterator<number> {}`, `SpecialIterator` is not a
        // reference to `Iterator`, but its `next` member derives exclusively from `Iterator`.
        if (len(methodSignatures) == 1 && methodType.symbol != null)
        {
            var globalGeneratorType = resolver.getGlobalGeneratorType();
            var globalIteratorType = resolver.getGlobalIteratorType();
            var isGeneratorMethod = globalGeneratorType.symbol != null && globalGeneratorType.symbol.Members().Get(methodName) == methodType.symbol;
            var isIteratorMethod = !isGeneratorMethod && globalIteratorType.symbol != null && globalIteratorType.symbol.Members().Get(methodName) == methodType.symbol;
            if (isGeneratorMethod || isIteratorMethod)
            {
                var typeParameters = CoreUtil.IfElse(isGeneratorMethod, globalGeneratorType, globalIteratorType).AsInterfaceType().TypeParameters();
                var mapper = methodType.Mapper();
                Type mappedNextType = null;
                if (methodName == "next")
                {
                    mappedNextType = getMappedType(typeParameters[2], mapper);
                }
                return new IterationTypes { yieldType = getMappedType(typeParameters[0], mapper), returnType = getMappedType(typeParameters[1], mapper), nextType = mappedNextType };
            }
        }
        // Extract the first parameter and return type of each signature.
        List<Type> methodParameterTypes = null;
        List<Type> methodReturnTypes = null;
        foreach (var signature in methodSignatures)
        {
            if (methodName != "throw" && len(signature.parameters) != 0)
            {
                (methodParameterTypes ??= new()).Add(getTypeAtPosition(signature, 0));
            }
            (methodReturnTypes ??= new()).Add(getReturnTypeOfSignature(signature));
        }
        // Resolve the *next* or *return* type from the first parameter of a `next()` or
        // `return()` method, respectively.
        var returnTypes = new List<Type>();
        Type nextType = null;
        if (methodName != "throw")
        {
            Type methodParameterType;
            if (methodParameterTypes != null)
            {
                methodParameterType = getUnionType(methodParameterTypes.ToArray());
            }
            else
            {
                methodParameterType = unknownType;
            }
            if (methodName == "next")
            {
                // The value of `next(value)` is *not* awaited by async generators
                nextType = methodParameterType;
            }
            else if (methodName == "return")
            {
                // The value of `return(value)` *is* awaited by async generators
                var resolvedMethodParameterType = CoreUtil.OrElse(resolver.resolveIterationType(methodParameterType, errorNode), anyType);
                returnTypes.Add(resolvedMethodParameterType);
            }
        }
        // Resolve the *yield* and *return* types from the return type of the method (i.e. `IteratorResult`)
        Type yieldType;
        Type methodReturnType;
        if (methodReturnTypes != null)
        {
            methodReturnType = getIntersectionType(methodReturnTypes.ToArray());
        }
        else
        {
            methodReturnType = neverType;
        }
        var resolvedMethodReturnType = CoreUtil.OrElse(resolver.resolveIterationType(methodReturnType, errorNode), anyType);
        var iterationTypes = getIterationTypesOfIteratorResult(resolvedMethodReturnType);
        if (!iterationTypes.hasTypes())
        {
            if (errorNode != null)
            {
                reportDiagnostic(NewDiagnosticForNode(errorNode, resolver.mustHaveAValueDiagnostic, methodName), diagnosticOutput);
            }
            yieldType = anyType;
            returnTypes.Add(anyType);
        }
        else
        {
            yieldType = iterationTypes.yieldType;
            returnTypes.Add(iterationTypes.returnType);
        }
        return new IterationTypes { yieldType = yieldType, returnType = getUnionType(returnTypes.ToArray()), nextType = nextType };
    }

    // Gets the *yield* and *return* types of an `IteratorResult`-like type.
    //
    // If we are unable to determine a *yield* or a *return* type, `noIterationTypes` is
    // returned to indicate to the caller that it should handle the error. Otherwise, an
    // `IterationTypes` record is returned.
    internal IterationTypes getIterationTypesOfIteratorResult(Type t)
    {
        if (IsTypeAny(t))
        {
            return new IterationTypes { yieldType = anyType, returnType = anyType, nextType = anyType };
        }
        // As an optimization, if the type is an instantiation of one of the global `IteratorYieldResult<T>`
        // or `IteratorReturnResult<TReturn>` types, then just grab its type argument.
        if (isReferenceToType(t, getGlobalIteratorYieldResultType()))
        {
            return new IterationTypes { yieldType = getTypeArguments(t)[0] };
        }
        if (isReferenceToType(t, getGlobalIteratorReturnResultType()))
        {
            return new IterationTypes { returnType = getTypeArguments(t)[0] };
        }
        // Choose any constituents that can produce the requested iteration type.
        var yieldIteratorResult = filterType(t, isYieldIteratorResult);
        Type yieldType = null;
        if (yieldIteratorResult != neverType)
        {
            yieldType = getTypeOfPropertyOfType(yieldIteratorResult, "value" /* as __String */);
        }
        var returnIteratorResult = filterType(t, isReturnIteratorResult);
        Type returnType = null;
        if (returnIteratorResult != neverType)
        {
            returnType = getTypeOfPropertyOfType(returnIteratorResult, "value" /* as __String */);
        }
        if (yieldType == null && returnType == null)
        {
            return default;
        }
        // From https://tc39.github.io/ecma262/#sec-iteratorresult-interface
        // > ... If the iterator does not have a return value, `value` is `undefined`. In that case, the
        // > `value` property may be absent from the conforming object if it does not inherit an explicit
        // > `value` property.
        return new IterationTypes { yieldType = yieldType, returnType = CoreUtil.OrElse(returnType, voidType) };
    }

    internal bool isYieldIteratorResult(Type t) => isIteratorResult(t, IterationTypeKind.Yield);

    internal bool isReturnIteratorResult(Type t) => isIteratorResult(t, IterationTypeKind.Return);

    internal bool isIteratorResult(Type t, IterationTypeKind kind)
    {
        // From https://tc39.github.io/ecma262/#sec-iteratorresult-interface:
        // > [done] is the result status of an iterator `next` method call. If the end of the iterator was reached `done` is `true`.
        // > If the end was not reached `done` is `false` and a value is available.
        // > If a `done` property (either own or inherited) does not exist, it is consider to have the value `false`.
        var doneType = CoreUtil.OrElse(getTypeOfPropertyOfType(t, "done"), falseType);
        return isTypeAssignableTo(CoreUtil.IfElse(kind == IterationTypeKind.Yield, falseType, trueType), doneType);
    }

    internal Diagnostic reportTypeNotIterableError(Node errorNode, Type t, bool allowAsyncIterables)
    {
        Message message;
        if (allowAsyncIterables)
        {
            message = Diagnostics.Type_0_must_have_a_Symbol_asyncIterator_method_that_returns_an_async_iterator;
        }
        else
        {
            message = Diagnostics.Type_0_must_have_a_Symbol_iterator_method_that_returns_an_iterator;
        }
        var suggestAwait = getAwaitedTypeOfPromise(t) != null || (!allowAsyncIterables &&
            AstUtil.IsForOfStatement(errorNode.Parent) &&
            errorNode.Parent.Expression() == errorNode &&
            getGlobalAsyncIterableType() != emptyGenericType &&
            isTypeAssignableTo(t, createTypeFromGenericGlobalType(getGlobalAsyncIterableType(), [anyType, anyType, anyType])));
        return errorAndMaybeSuggestAwait(errorNode, suggestAwait, message, TypeToString(t));
    }

    internal (Message, bool) getIterationDiagnosticDetails(IterationUse use, Type inputType, bool allowsStrings)
    {
        var yieldType = getIterationTypeOfIterable(use, IterationTypeKind.Yield, inputType, null /*errorNode*/);
        if (yieldType != null)
        {
            return (Diagnostics.Type_0_can_only_be_iterated_through_when_using_the_downlevelIteration_flag_or_with_a_target_of_es2015_or_higher, false);
        }
        if (inputType.symbol != null && isES2015OrLaterIterable(inputType.symbol.Name()))
        {
            return (Diagnostics.Type_0_can_only_be_iterated_through_when_using_the_downlevelIteration_flag_or_with_a_target_of_es2015_or_higher, true);
        }
        if (allowsStrings)
        {
            return (Diagnostics.Type_0_is_not_an_array_type_or_a_string_type, true);
        }
        return (Diagnostics.Type_0_is_not_an_array_type, true);
    }
    internal void checkAliasSymbol(Node node)
    {
        var symbol = getSymbolOfDeclaration(node);
        var target = resolveAlias(symbol);
        if (target == unknownSymbol)
        {
            return;
        }
        // For external modules, `symbol` represents the local symbol for an alias.
        // This local symbol will merge any other local declarations (excluding other aliases)
        // and symbol.flags will contains combined representation for all merged declaration.
        // Based on symbol.flags we can compute a set of excluded meanings (meaning that resolved alias should not have,
        // otherwise it will conflict with some local declaration). Note that in addition to normal flags we include matching SymbolFlags.Export*
        // in order to prevent collisions with declarations that were exported from the current module (they still contribute to local names).
        symbol = getMergedSymbol(CoreUtil.OrElse(symbol.ExportSymbol(), symbol));
        var targetFlags = getSymbolFlags(target);
        // A type-only import/export will already have a grammar error in a JS file, so no need to issue more errors within
        if (AstUtil.IsInJSFile(node) && (targetFlags & SymbolFlags.Value) == 0 && !AstUtil.IsTypeOnlyImportOrExportDeclaration(node))
        {
            var errorNode = CoreUtil.OrElse(node.PropertyNameOrName(), node);
            Debug.Assert(node.Kind != Kind.NamespaceExport);
            if (AstUtil.IsExportSpecifier(node))
            {
                var diag = error(errorNode, Diagnostics.Types_cannot_appear_in_export_declarations_in_JavaScript_files);
                var sourceSymbol = AstUtil.GetSourceFileOfNode(node).AsNode().Symbol();
                if (sourceSymbol != null)
                {
                    var alreadyExportedSymbol = sourceSymbol.Exports().Get(node.PropertyNameOrName().Text());
                    if (alreadyExportedSymbol == target)
                    {
                        var exportingDeclaration = CoreUtil.Find(alreadyExportedSymbol.Declarations(), AstUtil.IsJSTypeAliasDeclaration);
                        if (exportingDeclaration != null)
                        {
                            diag.AddRelatedInfo(NewDiagnosticForNode(exportingDeclaration, Diagnostics.X_0_is_automatically_exported_here, alreadyExportedSymbol.Name()));
                        }
                    }
                }
            }
            else
            {
                var identifierText = symbol.Name();
                if (AstUtil.IsIdentifier(errorNode))
                {
                    identifierText = errorNode.Text();
                }
                var specifierText = "...";
                var importDeclaration = AstUtil.FindAncestor(node, n => AstUtil.IsImportOrImportEqualsDeclaration(n) || AstUtil.IsVariableDeclaration(n));
                if (importDeclaration != null)
                {
                    var moduleSpecifier = TryGetModuleSpecifierFromDeclaration(importDeclaration);
                    if (moduleSpecifier != null)
                    {
                        specifierText = moduleSpecifier.Text();
                    }
                }
                var importText = "import(\"" + specifierText + "\")";
                if (AstUtil.IsImportSpecifier(node))
                {
                    importText = importText + "." + identifierText;
                }
                error(errorNode, Diagnostics.X_0_is_a_type_and_cannot_be_imported_in_JavaScript_files_Use_1_in_a_JSDoc_type_annotation, identifierText, importText);
            }
            return;
        }
        var excludedMeanings = CoreUtil.IfElse((symbol.Flags() & (SymbolFlags.Value | SymbolFlags.ExportValue)) != 0, SymbolFlags.Value, SymbolFlags.None) |
            CoreUtil.IfElse((symbol.Flags() & SymbolFlags.Type) != 0, SymbolFlags.Type, SymbolFlags.None) |
            CoreUtil.IfElse((symbol.Flags() & SymbolFlags.Namespace) != 0, SymbolFlags.Namespace, SymbolFlags.None);
        if ((targetFlags & excludedMeanings) != 0)
        {
            var message = CoreUtil.IfElse(AstUtil.IsExportSpecifier(node),
                Diagnostics.Export_declaration_conflicts_with_exported_declaration_of_0,
                Diagnostics.Import_declaration_conflicts_with_local_declaration_of_0);
            error(node, message, symbolToString(symbol));
        }
        else if (!AstUtil.IsExportSpecifier(node))
        {
            // Look at 'compilerOptions.isolatedModules' and not 'getIsolatedModules(...)' (which considers 'verbatimModuleSyntax')
            // here because 'verbatimModuleSyntax' will already have an error for importing a type without 'import type'.
            var appearsValueyToTranspiler = compilerOptions.IsolatedModules.IsTrue() && AstUtil.FindAncestor(node, AstUtil.IsTypeOnlyImportOrExportDeclaration) == null;
            if (appearsValueyToTranspiler && (symbol.Flags() & (SymbolFlags.Value | SymbolFlags.ExportValue)) != 0)
            {
                error(node, Diagnostics.Import_0_conflicts_with_local_value_so_must_be_declared_with_a_type_only_import_when_isolatedModules_is_enabled, symbolToString(symbol), getIsolatedModulesLikeFlagName());
            }
        }
        if (compilerOptions.GetIsolatedModules() && !AstUtil.IsTypeOnlyImportOrExportDeclaration(node) && (node.Flags & NodeFlags.Ambient) == 0)
        {
            var typeOnlyAlias = getTypeOnlyAliasDeclaration(symbol);
            var isType = (targetFlags & SymbolFlags.Value) == 0;
            if (isType || typeOnlyAlias != null)
            {
                switch (node.Kind)
                {
                    case Kind.ImportClause:
                    case Kind.ImportSpecifier:
                    case Kind.ImportEqualsDeclaration:
                        if (compilerOptions.VerbatimModuleSyntax.IsTrue())
                        {
                            Debug.Assert(node.Name() != null, "An ImportClause with a symbol should have a name");
                            Message message;
                            if (compilerOptions.VerbatimModuleSyntax.IsTrue() && AstUtil.IsInternalModuleImportEqualsDeclaration(node))
                            {
                                message = Diagnostics.An_import_alias_cannot_resolve_to_a_type_or_type_only_declaration_when_verbatimModuleSyntax_is_enabled;
                            }
                            else if (isType)
                            {
                                message = Diagnostics.X_0_is_a_type_and_must_be_imported_using_a_type_only_import_when_verbatimModuleSyntax_is_enabled;
                            }
                            else
                            {
                                message = Diagnostics.X_0_resolves_to_a_type_only_declaration_and_must_be_imported_using_a_type_only_import_when_verbatimModuleSyntax_is_enabled;
                            }
                            var name = node.PropertyNameOrName().Text();
                            addTypeOnlyDeclarationRelatedInfo(error(node, message, name), CoreUtil.IfElse(isType, null, typeOnlyAlias), name);
                        }
                        if (isType && node.Kind == Kind.ImportEqualsDeclaration && AstUtil.HasModifier(node, ModifierFlags.Export))
                        {
                            error(node, Diagnostics.Cannot_use_export_import_on_a_type_or_type_only_namespace_when_0_is_enabled, getIsolatedModulesLikeFlagName());
                        }
                        break;
                    case Kind.ExportSpecifier:
                        // Don't allow re-exporting an export that will be elided when `--isolatedModules` is set.
                        // The exception is that `import type { A } from './a'; export { A }` is allowed
                        // because single-file analysis can determine that the export should be dropped.
                        if (compilerOptions.VerbatimModuleSyntax.IsTrue() || AstUtil.GetSourceFileOfNode(typeOnlyAlias) != AstUtil.GetSourceFileOfNode(node))
                        {
                            var name = node.PropertyNameOrName().Text();
                            Diagnostic diagnostic;
                            if (isType)
                            {
                                diagnostic = error(node, Diagnostics.Re_exporting_a_type_when_0_is_enabled_requires_using_export_type, getIsolatedModulesLikeFlagName());
                            }
                            else
                            {
                                diagnostic = error(node, Diagnostics.X_0_resolves_to_a_type_only_declaration_and_must_be_re_exported_using_a_type_only_re_export_when_1_is_enabled, name, getIsolatedModulesLikeFlagName());
                            }
                            addTypeOnlyDeclarationRelatedInfo(diagnostic, CoreUtil.IfElse(isType, null, typeOnlyAlias), name);
                        }
                        break;
                }
            }
            if (compilerOptions.VerbatimModuleSyntax.IsTrue() && !AstUtil.IsImportEqualsDeclaration(node) && !AstUtil.IsInJSFile(node) && program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.CommonJS)
            {
                error(node, getVerbatimModuleSyntaxErrorMessage(node));
            }
            else if (moduleKind == ModuleKind.Preserve && !AstUtil.IsImportEqualsDeclaration(node) && !AstUtil.IsVariableDeclaration(node) && !AstUtil.IsBindingElement(node) && program.GetEmitModuleFormatOfFile(AstUtil.GetSourceFileOfNode(node)) == ModuleKind.CommonJS)
            {
                // In `--module preserve`, ESM input syntax emits ESM output syntax, but there will be times
                // when we look at the `impliedNodeFormat` of this file and decide it's CommonJS (i.e., currently,
                // only if the file extension is .cjs/.cts). To avoid that inconsistency, we disallow ESM syntax
                // in files that are unambiguously CommonJS in this mode.
                error(node, Diagnostics.ECMAScript_module_syntax_is_not_allowed_in_a_CommonJS_module_when_module_is_set_to_preserve);
            }
            if (compilerOptions.VerbatimModuleSyntax.IsTrue() && !AstUtil.IsTypeOnlyImportOrExportDeclaration(node) && (node.Flags & NodeFlags.Ambient) == 0 && (targetFlags & SymbolFlags.ConstEnum) != 0)
            {
                var constEnumDeclaration = target.ValueDeclaration();
                if (constEnumDeclaration != null && (constEnumDeclaration.Flags & NodeFlags.Ambient) != 0)
                {
                    var redirect = program.GetProjectReferenceFromOutputDts(AstUtil.GetSourceFileOfNode(constEnumDeclaration).PathKey());
                    if (redirect == null || !redirect.Resolved.CompilerOptions().ShouldPreserveConstEnums())
                    {
                        error(node, Diagnostics.Cannot_access_ambient_const_enums_when_0_is_enabled, getIsolatedModulesLikeFlagName());
                    }
                }
            }
        }
        if (AstUtil.IsImportSpecifier(node))
        {
            var targetSymbol = resolveAliasWithDeprecationCheck(symbol, node);
            if (isDeprecatedSymbol(targetSymbol) && targetSymbol.Declarations() != null)
            {
                addDeprecatedSuggestion(node, targetSymbol.Declarations(), targetSymbol.Name());
            }
        }
    }

    internal bool areDeclarationFlagsIdentical(Node left, Node right)
    {
        if (AstUtil.IsParameterDeclaration(left) && AstUtil.IsVariableDeclaration(right) || AstUtil.IsVariableDeclaration(left) && AstUtil.IsParameterDeclaration(right))
        {
            // Differences in optionality between parameters and variables are allowed.
            return true;
        }
        if (isOptionalDeclaration(left) != isOptionalDeclaration(right))
        {
            return false;
        }
        var interestingFlags = ModifierFlags.Private | ModifierFlags.Protected | ModifierFlags.Async | ModifierFlags.Abstract | ModifierFlags.Readonly | ModifierFlags.Static;
        return getSelectedModifierFlags(left, interestingFlags) == getSelectedModifierFlags(right, interestingFlags);
    }

    internal void checkTypeAliasDeclaration(Node node)
    {
        // Grammar checking
        checkGrammarModifiers(node);
        checkTypeNameIsReserved(node.Name(), Diagnostics.Type_alias_name_cannot_be_0);
        if (!containerAllowsBlockScopedVariable(node.Parent))
        {
            grammarErrorOnNode(node, Diagnostics.X_0_declarations_can_only_be_declared_inside_a_block, "type");
        }
        checkExportsOnMergedDeclarations(node);

        var typeNode = node.Type();
        var typeParameters = node.TypeParameters();
        checkTypeParameters(typeParameters);
        if (typeNode != null && typeNode.Kind == Kind.IntrinsicKeyword)
        {
            intrinsicTypeKinds.TryGetValue(node.Name().Text(), out var intrinsicKind); // Go: a missing key yields the zero value (Unknown)
            if (!(len(typeParameters) == 0 && node.Name().Text() == "BuiltinIteratorReturn" ||
                len(typeParameters) == 1 && intrinsicKind != IntrinsicTypeKind.Unknown))
            {
                error(typeNode, Diagnostics.The_intrinsic_keyword_can_only_be_used_to_declare_compiler_provided_intrinsic_types);
            }
            // The `intrinsic` keyword is a leaf type node with no child nodes to check,
            // so skipping the checkSourceElement below visits nothing.
            return;
        }
        checkSourceElement(typeNode);
        registerForUnusedIdentifiersCheck(node);
    }

    internal void checkTypeNameIsReserved(Node name, Message message)
    {
        // TS 1.0 spec (April 2014): 3.6.1
        // The predefined type keywords are reserved and cannot be used as names of user defined types.
        switch (name.Text())
        {
            case "any":
            case "unknown":
            case "never":
            case "number":
            case "bigint":
            case "boolean":
            case "string":
            case "symbol":
            case "void":
            case "object":
            case "undefined":
                error(name, message, name.Text());
                break;
        }
    }

    internal void checkExportsOnMergedDeclarations(Node node)
    {
        // If localSymbol is defined on node then node itself is exported - check is required.
        var symbol = node.LocalSymbol();
        if (symbol == null)
        {
            // Local symbol is undefined => this declaration is non-exported.
            // However, symbol might contain other declarations that are exported.
            symbol = getSymbolOfDeclaration(node);
            if (symbol.ExportSymbol() == null)
            {
                // This is a pure local symbol (all declarations are non-exported) - no need to check anything.
                return;
            }
        }
        if (len(symbol.Declarations()) < 2 || !mergedExportsChecked.AddIfAbsent(symbol))
        {
            return;
        }
        var exportedDeclarationSpaces = DeclarationSpaces.None;
        var nonExportedDeclarationSpaces = DeclarationSpaces.None;
        var defaultExportedDeclarationSpaces = DeclarationSpaces.None;
        foreach (var d in symbol.Declarations() ?? [])
        {
            var declarationSpaces = getDeclarationSpaces(d);
            var effectiveDeclarationFlags = getEffectiveDeclarationFlags(d, ModifierFlags.Export | ModifierFlags.Default);
            if ((effectiveDeclarationFlags & ModifierFlags.Export) != 0)
            {
                if ((effectiveDeclarationFlags & ModifierFlags.Default) != 0)
                {
                    defaultExportedDeclarationSpaces |= declarationSpaces;
                }
                else
                {
                    exportedDeclarationSpaces |= declarationSpaces;
                }
            }
            else
            {
                nonExportedDeclarationSpaces |= declarationSpaces;
            }
        }
        // Spaces for anything not declared a 'default export'.
        var nonDefaultExportedDeclarationSpaces = exportedDeclarationSpaces | nonExportedDeclarationSpaces;
        var commonDeclarationSpacesForExportsAndLocals = exportedDeclarationSpaces & nonExportedDeclarationSpaces;
        var commonDeclarationSpacesForDefaultAndNonDefault = defaultExportedDeclarationSpaces & nonDefaultExportedDeclarationSpaces;
        if (commonDeclarationSpacesForExportsAndLocals != 0 || commonDeclarationSpacesForDefaultAndNonDefault != 0)
        {
            // declaration spaces for exported and non-exported declarations intersect
            foreach (var d in symbol.Declarations() ?? [])
            {
                var declarationSpaces = getDeclarationSpaces(d);
                var name = AstUtil.GetNameOfDeclaration(d);
                // Only error on the declarations that contributed to the intersecting spaces.
                if ((declarationSpaces & commonDeclarationSpacesForDefaultAndNonDefault) != 0)
                {
                    error(name, Diagnostics.Merged_declaration_0_cannot_include_a_default_export_declaration_Consider_adding_a_separate_export_default_0_declaration_instead, ScannerUtil.DeclarationNameToString(name));
                }
                else if ((declarationSpaces & commonDeclarationSpacesForExportsAndLocals) != 0)
                {
                    error(name, Diagnostics.Individual_declarations_in_merged_declaration_0_must_be_all_exported_or_all_local, ScannerUtil.DeclarationNameToString(name));
                }
            }
        }
    }

    internal DeclarationSpaces getDeclarationSpaces(Node node)
    {
        switch (node.Kind)
        {
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.JSDocTypedefTag:
            case Kind.JSDocCallbackTag:
                return DeclarationSpaces.ExportType;
            case Kind.ModuleDeclaration:
                if (AstUtil.IsAmbientModule(node) || AstUtil.GetModuleInstanceState(node) != ModuleInstanceState.NonInstantiated)
                {
                    return DeclarationSpaces.ExportNamespace | DeclarationSpaces.ExportValue;
                }
                return DeclarationSpaces.ExportNamespace;
            case Kind.ClassDeclaration:
            case Kind.EnumDeclaration:
            case Kind.EnumMember:
                return DeclarationSpaces.ExportType | DeclarationSpaces.ExportValue;
            case Kind.SourceFile:
                return DeclarationSpaces.ExportType | DeclarationSpaces.ExportValue | DeclarationSpaces.ExportNamespace;
            case Kind.ExportAssignment:
            case Kind.BinaryExpression:
                Node expression;
                if (AstUtil.IsExportAssignment(node))
                {
                    expression = node.Expression();
                }
                else
                {
                    expression = node.AsBinaryExpression().Right;
                }
                // Export assigned entity name expressions act as aliases and should fall through, otherwise they export values.
                if (!AstUtil.IsEntityNameExpression(expression) || (getSymbolOfDeclaration(node).Flags() & SymbolFlags.Alias) == 0)
                {
                    return DeclarationSpaces.ExportValue;
                }
                // The below options all declare an Alias, which is allowed to merge with other values within the importing module.
                goto case Kind.ImportEqualsDeclaration;
            case Kind.ImportEqualsDeclaration:
            case Kind.NamespaceImport:
            case Kind.ImportClause:
                var result = DeclarationSpaces.None;
                var target = resolveAlias(getSymbolOfDeclaration(node));
                foreach (var d in target.Declarations() ?? [])
                {
                    result |= getDeclarationSpaces(d);
                }
                return result;
            case Kind.VariableDeclaration:
            case Kind.BindingElement:
            case Kind.FunctionDeclaration:
            case Kind.ImportSpecifier:
                return DeclarationSpaces.ExportValue;
            case Kind.MethodSignature:
            case Kind.PropertySignature:
                return DeclarationSpaces.ExportType;
        }
        throw new InvalidOperationException("Unhandled case in getDeclarationSpaces: " + node.Kind.String());
    }

    internal void checkTypeParameters(Node[] typeParameterDeclarations)
    {
        var seenDefault = false;
        for (var i = 0; i < len(typeParameterDeclarations); i++)
        {
            var node = typeParameterDeclarations[i];
            checkTypeParameter(node);
            var defaultTypeNode = node.AsTypeParameterDeclaration().DefaultType;
            if (defaultTypeNode != null)
            {
                seenDefault = true;
                checkTypeParametersNotReferenced(defaultTypeNode, typeParameterDeclarations, i);
            }
            else if (seenDefault)
            {
                error(node, Diagnostics.Required_type_parameters_may_not_follow_optional_type_parameters);
            }
            for (var j = 0; j < i; j++)
            {
                if (typeParameterDeclarations[j].Symbol() == node.Symbol())
                {
                    error(node.Name(), Diagnostics.Duplicate_identifier_0, ScannerUtil.DeclarationNameToString(node.Name()));
                }
            }
        }
    }

    // Check that type parameter defaults only reference previously declared type parameters */
    internal void checkTypeParametersNotReferenced(Node root, Node[] typeParameters, int index)
    {
        bool visit(Node node)
        {
            if (AstUtil.IsTypeReferenceNode(node))
            {
                var t = getTypeFromTypeReference(node);
                if ((t.flags & TypeFlags.TypeParameter) != 0)
                {
                    for (var i = index; i < len(typeParameters); i++)
                    {
                        if (t.symbol == getSymbolOfDeclaration(typeParameters[i]))
                        {
                            error(node, Diagnostics.Type_parameter_defaults_can_only_reference_previously_declared_type_parameters);
                        }
                    }
                }
            }
            return node.ForEachChild(visit);
        }
        visit(root);
    }

    internal void registerForUnusedIdentifiersCheck(Node node)
    {
        var sourceFile = AstUtil.GetSourceFileOfNode(node);
        var links = sourceFileLinks.Get(sourceFile);
        (links.identifierCheckNodes ??= new()).Add(node);
    }

    internal void checkUnusedIdentifiers(Node[] potentiallyUnusedIdentifiers)
    {
        if (potentiallyUnusedIdentifiers == null)
        {
            return;
        }
        foreach (var node in potentiallyUnusedIdentifiers)
        {
            switch (node.Kind)
            {
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                    checkUnusedClassMembers(node);
                    checkUnusedTypeParameters(node);
                    break;
                case Kind.SourceFile:
                case Kind.ModuleDeclaration:
                case Kind.Block:
                case Kind.CaseBlock:
                case Kind.ForStatement:
                case Kind.ForInStatement:
                case Kind.ForOfStatement:
                case Kind.ClassStaticBlockDeclaration:
                    checkUnusedLocalsAndParameters(node);
                    break;
                case Kind.Constructor:
                case Kind.FunctionExpression:
                case Kind.FunctionDeclaration:
                case Kind.ArrowFunction:
                case Kind.MethodDeclaration:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                    // Only report unused parameters on the implementation, not overloads.
                    if (node.Body() != null)
                    {
                        checkUnusedLocalsAndParameters(node);
                    }
                    checkUnusedTypeParameters(node);
                    break;
                case Kind.MethodSignature:
                case Kind.CallSignature:
                case Kind.ConstructSignature:
                case Kind.FunctionType:
                case Kind.ConstructorType:
                case Kind.TypeAliasDeclaration:
                case Kind.JSTypeAliasDeclaration:
                case Kind.InterfaceDeclaration:
                    checkUnusedTypeParameters(node);
                    break;
                case Kind.InferType:
                    checkUnusedInferTypeParameter(node);
                    break;
                default:
                    throw new InvalidOperationException("Unhandled case in checkUnusedIdentifiers");
            }
        }
    }

    internal bool isReferenced(Symbol symbol) => symbolReferenceLinks.Get(symbol).referenceKinds != 0;

    internal void reportUnusedVariable(Node location, Diagnostic diagnostic)
    {
        while (AstUtil.IsBindingElement(location) || AstUtil.IsBindingPattern(location))
        {
            location = location.Parent;
        }
        reportUnused(location, CoreUtil.IfElse(AstUtil.IsParameterDeclaration(location), UnusedKind.Parameter, UnusedKind.Local), diagnostic);
    }

    internal void reportUnused(Node location, UnusedKind kind, Diagnostic diagnostic)
    {
        if ((location.Flags & (NodeFlags.Ambient | NodeFlags.ThisNodeOrAnySubNodesHasError)) == 0)
        {
            var isError = unusedIsError(kind);
            if (isError)
            {
                addDiagnostic(diagnostic);
            }
            else
            {
                var suggestion = diagnostic.Clone(); // Go: suggestion := *diagnostic
                suggestion.SetCategory(Category.Suggestion);
                addSuggestionDiagnostic(suggestion);
            }
        }
    }

    internal bool unusedIsError(UnusedKind kind)
    {
        switch (kind)
        {
            case UnusedKind.Local:
                return compilerOptions.NoUnusedLocals.IsTrue();
            case UnusedKind.Parameter:
                return compilerOptions.NoUnusedParameters.IsTrue();
            default:
                throw new InvalidOperationException("Unhandled case in unusedIsError");
        }
    }

    internal void checkUnusedClassMembers(Node node)
    {
        foreach (var member in node.Members() ?? [])
        {
            switch (member.Kind)
            {
                case Kind.MethodDeclaration:
                case Kind.PropertyDeclaration:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                    if (AstUtil.IsSetAccessorDeclaration(member) && (member.Symbol().Flags() & SymbolFlags.GetAccessor) != 0)
                    {
                        break; // Already would have reported an error on the getter.
                    }
                    var symbol = getSymbolOfDeclaration(member);
                    if (!isReferenced(symbol) && (AstUtil.HasModifier(member, ModifierFlags.Private) || member.Name() != null && AstUtil.IsPrivateIdentifier(member.Name())) && (member.Flags & NodeFlags.Ambient) == 0)
                    {
                        reportUnused(member, UnusedKind.Local, NewDiagnosticForNode(member.Name(), Diagnostics.X_0_is_declared_but_its_value_is_never_read, symbolToString(symbol)));
                    }
                    break;
                case Kind.Constructor:
                    foreach (var parameter in member.AsConstructorDeclaration().Parameters.Nodes ?? [])
                    {
                        if (!isReferenced(parameter.Symbol()) && AstUtil.HasSyntacticModifier(parameter, ModifierFlags.Private))
                        {
                            reportUnused(parameter, UnusedKind.Local, NewDiagnosticForNode(parameter.Name(), Diagnostics.Property_0_is_declared_but_its_value_is_never_read, AstUtil.SymbolName(parameter.Symbol())));
                        }
                    }
                    break;
                case Kind.IndexSignature:
                case Kind.SemicolonClassElement:
                case Kind.ClassStaticBlockDeclaration:
                case Kind.JSTypeAliasDeclaration:
                    // Can't be private
                    break;
                default:
                    throw new InvalidOperationException("Unhandled case in checkUnusedClassMembers");
            }
        }
    }

    internal void checkUnusedLocalsAndParameters(Node node)
    {
        var variableParents = new Set<Node>();
        Dictionary<Node, List<Node>> importClauses = null;
        foreach (var (_, local) in node.Locals().All())
        {
            var referenceKinds = symbolReferenceLinks.Get(local).referenceKinds;
            if ((local.Flags() & SymbolFlags.TypeParameter) != 0 && ((local.Flags() & SymbolFlags.Variable) == 0 || (referenceKinds & SymbolFlags.Variable) != 0) ||
                (local.Flags() & SymbolFlags.TypeParameter) == 0 && (referenceKinds != 0 || local.ExportSymbol() != null ||
                    (local.Flags() & SymbolFlags.ModuleExports) != 0))
            {
                continue;
            }
            foreach (var declaration in local.Declarations() ?? [])
            {
                if (AstUtil.IsVariableDeclaration(declaration) || AstUtil.IsParameterDeclaration(declaration) || AstUtil.IsBindingElement(declaration))
                {
                    variableParents.Add(AstUtil.GetRootDeclaration(declaration).Parent);
                }
                else if (AstUtil.IsImportClause(declaration) || AstUtil.IsImportSpecifier(declaration) || AstUtil.IsNamespaceImport(declaration))
                {
                    if (!isIdentifierThatStartsWithUnderscore(declaration.Name()))
                    {
                        importClauses ??= new();
                        var importClause = importClauseFromImported(declaration);
                        if (!importClauses.TryGetValue(importClause, out var list))
                        {
                            list = new();
                            importClauses[importClause] = list;
                        }
                        list.Add(declaration);
                    }
                }
                else
                {
                    if (!AstUtil.IsTypeParameterDeclaration(declaration) && !AstUtil.IsAmbientModule(declaration))
                    {
                        reportUnusedLocal(declaration, AstUtil.SymbolName(local));
                    }
                }
            }
        }
        var parentKeys = variableParents.Keys();
        if (parentKeys != null)
        {
            foreach (var declaration in parentKeys)
            {
                if (AstUtil.IsVariableDeclarationList(declaration))
                {
                    reportUnusedVariables(declaration);
                }
                else
                {
                    reportUnusedParameters(declaration);
                }
            }
        }
        if (importClauses != null)
        {
            foreach (var (declaration, unuseds) in importClauses)
            {
                reportUnusedImports(declaration, unuseds.ToArray());
            }
        }
    }

    internal void reportUnusedLocal(Node node, string name)
    {
        var message = CoreUtil.IfElse(AstUtil.IsTypeDeclaration(node), Diagnostics.X_0_is_declared_but_never_used, Diagnostics.X_0_is_declared_but_its_value_is_never_read);
        reportUnused(node, UnusedKind.Local, NewDiagnosticForNode(CoreUtil.OrElse(node.Name(), node), message, name));
    }

    internal void reportUnusedVariables(Node node)
    {
        var declarations = node.AsVariableDeclarationList().Declarations.Nodes;
        if (len(declarations) > 1 && CoreUtil.Every(declarations, isUnreferencedVariableDeclaration))
        {
            reportUnusedVariable(node, NewDiagnosticForNode(node, Diagnostics.All_variables_are_unused));
        }
        else
        {
            reportUnusedVariableDeclarations(declarations);
        }
    }

    internal void reportUnusedParameters(Node node)
    {
        reportUnusedVariableDeclarations(node.Parameters());
    }

    internal void reportUnusedBindingElements(Node node)
    {
        var declarations = node.Elements();
        if (len(declarations) > 1 && CoreUtil.Every(declarations, isUnreferencedVariableDeclaration))
        {
            reportUnusedVariable(node, NewDiagnosticForNode(node, Diagnostics.All_destructured_elements_are_unused));
        }
        else
        {
            reportUnusedVariableDeclarations(declarations);
        }
    }

    internal void reportUnusedVariableDeclarations(Node[] declarations)
    {
        if (declarations == null)
        {
            return;
        }
        foreach (var declaration in declarations ?? [])
        {
            var name = declaration.Name();
            if (name != null && !AstUtil.IsParameterPropertyDeclaration(declaration, declaration.Parent) && !AstUtil.IsThisParameter(declaration))
            {
                if (AstUtil.IsBindingPattern(name))
                {
                    reportUnusedBindingElements(name);
                }
                else if (isUnreferencedVariableDeclaration(declaration))
                {
                    reportUnusedVariable(declaration, NewDiagnosticForNode(name, Diagnostics.X_0_is_declared_but_its_value_is_never_read, name.Text()));
                }
            }
        }
    }

    internal bool isUnreferencedVariableDeclaration(Node node)
    {
        var name = node.Name();
        if (name == null)
        {
            return true;
        }
        if (AstUtil.IsBindingPattern(name))
        {
            return CoreUtil.Every(node.Name().Elements(), isUnreferencedVariableDeclaration);
        }
        if ((symbolReferenceLinks.Get(getSymbolOfDeclaration(node)).referenceKinds & SymbolFlags.Variable) != 0)
        {
            return false;
        }
        if (AstUtil.IsBindingElement(node) && AstUtil.IsObjectBindingPattern(node.Parent))
        {
            // In `{ a, ...b }, `a` is considered used since it removes a property from `b`. `b` may still be unused though.
            var lastElement = CoreUtil.LastOrNil(node.Parent.Elements());
            if (node != lastElement && hasDotDotDotToken(lastElement))
            {
                return false;
            }
        }
        if ((AstUtil.IsParameterDeclaration(node) ||
            AstUtil.IsVariableDeclaration(node) && (AstUtil.IsForInOrOfStatement(node.Parent.Parent) || (getCombinedNodeFlagsCached(node) & NodeFlags.Using) != 0) ||
            AstUtil.IsBindingElement(node) && !(AstUtil.IsObjectBindingPattern(node.Parent) && node.PropertyName() == null)) &&
            isIdentifierThatStartsWithUnderscore(name))
        {
            return false;
        }
        return true;
    }

    internal void reportUnusedImports(Node node, Node[] unuseds)
    {
        var declarationCount = CoreUtil.IfElse(node.Name() != null, 1, 0);
        var namedBindings = node.AsImportClause().NamedBindings;
        if (namedBindings != null)
        {
            if (AstUtil.IsNamespaceImport(namedBindings))
            {
                declarationCount++;
            }
            else
            {
                declarationCount += len(namedBindings.Elements());
            }
        }
        if (declarationCount > 1 && declarationCount == len(unuseds))
        {
            reportUnused(node, UnusedKind.Local, NewDiagnosticForNode(node.Parent, Diagnostics.All_imports_in_import_declaration_are_unused));
        }
        else
        {
            foreach (var unused in unuseds)
            {
                reportUnusedLocal(unused, unused.Name().Text());
            }
        }
    }

    internal void checkUnusedInferTypeParameter(Node node)
    {
        var typeParameter = node.AsInferTypeNode().TypeParameter;
        if (isUnreferencedTypeParameter(typeParameter))
        {
            reportUnused(node, UnusedKind.Parameter, NewDiagnosticForNode(typeParameter.Name(), Diagnostics.X_0_is_declared_but_never_used, typeParameter.Name().Text()));
        }
    }

    internal void checkUnusedTypeParameters(Node node)
    {
        if (!allDeclarationsInSameSourceFile(getSymbolOfDeclaration(node)))
        {
            return;
        }
        var typeParameterList = node.TypeParameterList();
        if (typeParameterList == null)
        {
            return;
        }
        if (len(typeParameterList.Nodes) > 1 && CoreUtil.Every(typeParameterList.Nodes, isUnreferencedTypeParameter))
        {
            var file = AstUtil.GetSourceFileOfNode(node);
            var loc = rangeOfTypeParameters(file, typeParameterList);
            reportUnused(node, UnusedKind.Parameter, AstUtil.NewDiagnostic(file, loc, Diagnostics.All_type_parameters_are_unused));
        }
        else
        {
            foreach (var typeParameter in typeParameterList.Nodes ?? [])
            {
                if (isUnreferencedTypeParameter(typeParameter))
                {
                    reportUnused(node, UnusedKind.Parameter, NewDiagnosticForNode(typeParameter, Diagnostics.X_0_is_declared_but_never_used, typeParameter.Name().Text()));
                }
            }
        }
    }

    internal bool isUnreferencedTypeParameter(Node typeParameter) =>
        (symbolReferenceLinks.Get(getMergedSymbol(typeParameter.Symbol())).referenceKinds & SymbolFlags.TypeParameter) == 0 && !isIdentifierThatStartsWithUnderscore(typeParameter.Name());

    internal void checkUnusedRenamedBindingElements()
    {
        if (renamedBindingElementsInTypes == null)
        {
            return;
        }
        foreach (var node in renamedBindingElementsInTypes)
        {
            if (symbolReferenceLinks.Get(getSymbolOfDeclaration(node)).referenceKinds == 0)
            {
                var wrappingDeclaration = AstUtil.WalkUpBindingElementsAndPatterns(node);
                Debug.Assert(AstUtil.IsPartOfParameterDeclaration(wrappingDeclaration), "Only parameter declaration should be checked here");
                var diagnostic = NewDiagnosticForNode(node.Name(), Diagnostics.X_0_is_an_unused_renaming_of_1_Did_you_intend_to_use_it_as_a_type_annotation, ScannerUtil.DeclarationNameToString(node.Name()), ScannerUtil.DeclarationNameToString(node.PropertyName()));
                if (wrappingDeclaration.Type() == null)
                {
                    // entire parameter does not have type annotation, suggest adding an annotation
                    diagnostic.AddRelatedInfo(AstUtil.NewDiagnostic(AstUtil.GetSourceFileOfNode(wrappingDeclaration), CoreUtil.NewTextRange(wrappingDeclaration.End(), wrappingDeclaration.End()), Diagnostics.We_can_only_write_a_type_for_0_by_adding_a_type_for_the_entire_parameter_here, ScannerUtil.DeclarationNameToString(node.PropertyName())));
                }
                addDiagnostic(diagnostic);
            }
        }
    }

    internal void checkExpressionStatement(Node node)
    {
        // Grammar checking
        checkGrammarStatementInAmbientContext(node);
        checkExpression(node.Expression());
    }

    // Returns the type of an expression. Unlike checkExpression, this function is simply concerned
    // with computing the type and may not fully check all contained sub-expressions for errors.
    internal Type getTypeOfExpression(Node node)
    {
        // Don't bother caching types that require no flow analysis and are quick to compute.
        var quickType = getQuickTypeOfExpression(node);
        if (quickType != null)
        {
            return quickType;
        }
        // If a type has been cached for the node, return it.
        if (flowTypeCache != null && flowTypeCache.TryGetValue(node, out var cachedType) && cachedType != null)
        {
            return cachedType;
        }
        var startInvocationCount = flowInvocationCount;
        var t = checkExpressionEx(node, CheckMode.TypeOnly);
        // If control flow analysis was required to determine the type, it is worth caching.
        if (flowInvocationCount != startInvocationCount)
        {
            flowTypeCache ??= new();
            flowTypeCache[node] = t;
        }
        return t;
    }
}

public static partial class CheckerUtil
{
    internal static bool isInstantiatedModule(Node node, bool preserveConstEnums)
    {
        var moduleState = AstUtil.GetModuleInstanceState(node);
        return moduleState == ModuleInstanceState.Instantiated || preserveConstEnums && moduleState == ModuleInstanceState.ConstEnumOnly;
    }

    internal static Node getFirstNonAmbientClassOrFunctionDeclaration(Symbol symbol)
    {
        foreach (var declaration in symbol.Declarations() ?? [])
        {
            if ((AstUtil.IsClassDeclaration(declaration) || AstUtil.IsFunctionDeclaration(declaration) && AstUtil.NodeIsPresent(declaration.Body())) && (declaration.Flags & NodeFlags.Ambient) == 0)
            {
                return declaration;
            }
        }
        return null;
    }

    internal static bool hasTypeJsonImportAttribute(Node node)
    {
        var attributes = node.AsImportDeclaration().Attributes;
        return attributes != null && CoreUtil.Some(attributes.AsImportAttributes().Attributes.Nodes, attr =>
            attr.Name().Text() == "type" && AstUtil.IsStringLiteralLike(attr.AsImportAttribute().Value) && attr.AsImportAttribute().Value.Text() == "json");
    }

    internal static bool isContainedByNamespace(Node node)
    {
        var container = node.Parent;
        if (!AstUtil.IsSourceFile(container))
        {
            container = container.Parent;
        }
        return AstUtil.IsModuleDeclaration(container) && !AstUtil.IsAmbientModule(container);
    }

    internal static Message getVerbatimModuleSyntaxErrorMessage(Node node)
    {
        var sourceFile = AstUtil.GetSourceFileOfNode(node);
        var fileName = sourceFile.FileName();

        // Check if the file is .cts or .cjs (CommonJS-specific extensions)
        if (fileName.ExtensionIsOneOf([TsPathUtil.ExtensionCts, TsPathUtil.ExtensionCjs]))
        {
            return Diagnostics.ECMAScript_imports_and_exports_cannot_be_written_in_a_CommonJS_file_under_verbatimModuleSyntax;
        }
        // For .ts, .tsx, .js, etc.
        return Diagnostics.ECMAScript_imports_and_exports_cannot_be_written_in_a_CommonJS_file_under_verbatimModuleSyntax_Adjust_the_type_field_in_the_nearest_package_json_to_make_this_file_an_ECMAScript_module_or_adjust_your_verbatimModuleSyntax_module_and_moduleResolution_settings_in_TypeScript;
    }
    internal static bool isNotOverload(Node node) =>
        !AstUtil.IsFunctionDeclaration(node) && !AstUtil.IsMethodDeclaration(node) || node.Body() != null;

    internal static bool isES2015OrLaterIterable(string n)
    {
        switch (n)
        {
            case "Float32Array":
            case "Float64Array":
            case "Int16Array":
            case "Int32Array":
            case "Int8Array":
            case "NodeList":
            case "Uint16Array":
            case "Uint32Array":
            case "Uint8Array":
            case "Uint8ClampedArray":
                return true;
        }
        return false;
    }

    internal static bool isIdentifierThatStartsWithUnderscore(Node node) =>
        AstUtil.IsIdentifier(node) && node.Text() != "" && node.Text()[0] == '_';

    internal static Node importClauseFromImported(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportClause:
                return node;
            case Kind.NamespaceImport:
                return node.Parent;
            default:
                return node.Parent.Parent;
        }
    }
}

public partial struct IterationTypes
{
    internal readonly bool hasTypes() => yieldType != null || returnType != null || nextType != null;

    internal readonly Type getType(IterationTypeKind typeKind)
    {
        switch (typeKind)
        {
            case IterationTypeKind.Yield:
                return yieldType;
            case IterationTypeKind.Return:
                return returnType;
            case IterationTypeKind.Next:
                return nextType;
        }
        throw new InvalidOperationException("Unhandled case in getType(IterationTypeKind)");
    }
}

public sealed partial class IterationTypesResolver
{
    internal IterationTypes getResolvedIterationTypes(Type yieldType, Type returnType, Type nextType)
    {
        return new IterationTypes
        {
            yieldType = CoreUtil.OrElse(resolveIterationType(yieldType, null /*errorNode*/), yieldType),
            returnType = CoreUtil.OrElse(resolveIterationType(returnType, null /*errorNode*/), returnType),
            nextType = nextType,
        };
    }
}
