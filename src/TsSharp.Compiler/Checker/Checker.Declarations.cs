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
        foreach (var baseProperty in getPropertiesOfType(baseType))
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
                        foreach (var otherBaseType in getBaseTypes(t))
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
        foreach (var member in node.Members())
        {
            if (!AstUtil.HasAmbientModifier(member))
            {
                if (AstUtil.IsConstructorDeclaration(member))
                {
                    foreach (var param in member.Parameters())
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
        return getSpellingSuggestionForName(name, getPropertiesOfType(baseType), SymbolFlags.ClassMember);
    }

    internal void checkIndexConstraints(Type t, Symbol symbol, bool isStaticIndex)
    {
        var indexInfos = getIndexInfosOfType(t);
        if (len(indexInfos) == 0)
        {
            return;
        }
        foreach (var prop in getPropertiesOfObjectType(t))
        {
            if (!(isStaticIndex && (prop.Flags() & SymbolFlags.Prototype) != 0))
            {
                checkIndexConstraintForProperty(t, prop, getLiteralTypeFromProperty(prop, TypeFlags.StringOrNumberLiteralOrUnique, true /*includeNonPublic*/), getNonMissingTypeOfSymbol(prop));
            }
        }
        var typeDeclaration = symbol.ValueDeclaration();
        if (typeDeclaration != null && AstUtil.IsClassLike(typeDeclaration))
        {
            foreach (var member in typeDeclaration.Members())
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
            foreach (var info in indexInfos)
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
        foreach (var info in indexInfos)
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
        foreach (var info in indexInfos)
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
        var links = declaredTypeLinks.Get(getSymbolOfDeclaration(node));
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
        foreach (var declaration in indexSymbol.Declarations())
        {
            if (AstUtil.IsIndexSignatureDeclaration(declaration))
            {
                var parameters = declaration.Parameters();
                if (len(parameters) == 1 && parameters[0].Type() != null)
                {
                    foreach (var t in getTypeFromTypeNode(parameters[0].Type()).Distributed())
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
                foreach (var declaration in declarations)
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
        foreach (var member in node.Members())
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
        var links = declaredTypeLinks.Get(symbol);
        if (!links.interfaceChecked)
        {
            links.interfaceChecked = true;
            var firstInterfaceDeclaration = AstUtil.GetDeclarationOfKind(symbol, Kind.InterfaceDeclaration);
            var t = getDeclaredTypeOfSymbol(symbol);
            var typeWithThis = getTypeWithThisArgument(t, null, false);
            // run subsequent checks only if first set succeeded
            if (checkInheritedPropertiesAreIdentical(t, firstInterfaceDeclaration.Name()))
            {
                foreach (var baseType in getBaseTypes(t))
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
        foreach (var heritageElement in AstUtil.GetExtendsHeritageClauseElements(node))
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
            foreach (var prop in properties)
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
        var links = declaredTypeLinks.Get(enumSymbol);
        if (!links.enumChecked)
        {
            links.enumChecked = true;
            if (len(enumSymbol.Declarations()) > 1)
            {
                var firstEnumDeclaration = AstUtil.GetDeclarationOfKind(enumSymbol, Kind.EnumDeclaration);
                var enumIsConst = AstUtil.IsEnumConst(firstEnumDeclaration);
                // check that const is placed\omitted on all enum declarations
                foreach (var decl in enumSymbol.Declarations())
                {
                    if (AstUtil.IsEnumDeclaration(decl) && AstUtil.IsEnumConst(decl) != enumIsConst)
                    {
                        error(AstUtil.GetNameOfDeclaration(decl), Diagnostics.Enum_declarations_must_all_be_const_or_non_const);
                    }
                }
            }
            var seenEnumMissingInitialInitializer = false;
            foreach (var declaration in enumSymbol.Declarations())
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
                    foreach (var statement in node.Body().Statements())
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
                foreach (var decl in node.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes)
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
                    foreach (var el in name.Elements())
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
                            foreach (var binding in namedBindings.Elements())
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
        var links = typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var symbol = newSymbol(SymbolFlags.ObjectLiteral, AstUtil.InternalSymbolNameImportAttributes);
            var members = AstUtil.NewSymbolTable();
            foreach (var attribute in node.AsImportAttributes().Attributes.Nodes)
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
                foreach (var binding in exportDecl.ExportClause.Elements())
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
//PART2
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
        foreach (var declaration in symbol.Declarations())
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
//PART2STATIC
}
