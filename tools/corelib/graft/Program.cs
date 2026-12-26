// graft PATCH.dll IN.dll OUT.dll [USERS]: replaces or adds the types of PATCH in IN. With USERS, a list with commas: these types of IN, and no others,
// may refer to one that is replaced.
// Methods that both have get the body from PATCH; other methods, fields and types of PATCH are added. If a type is in both, both
// must have the same methods that are not private: otherwise .NET has changed, and PATCH has to be looked at again.
// What the code refers to is looked up by name in IN, so IN must define everything PATCH uses (System.Private.CoreLib).
// An extern method with [RuntimeImport] calls a function of the runtime. The attribute itself is internal in CoreLib, so PATCH has one that looks alike.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

ModuleDefinition patch = ModuleDefinition.ReadModule(args[0]), target = ModuleDefinition.ReadModule(args[1]);
var bodies = new List<(MethodDefinition From, MethodDefinition To)>();
TypeDefinition[] types = patch.Types.Where(t => t.Name is not "<Module>" and not "RuntimeImportAttribute" && t.CustomAttributes.All(a => a.AttributeType.Name != "CompilerGeneratedAttribute")).ToArray();

// Types first, then members, then code: each may refer to all of the ones before.
foreach (TypeDefinition type in types)
{
    if (target.GetType(type.FullName) is TypeDefinition replaced)
    {
        string[] Methods(TypeDefinition t) => t.Methods.Where(m => !m.IsPrivate).Select(m => $"{m.Name}({string.Join(", ", m.Parameters.Select(p => Name(p.ParameterType)))})").Order().ToArray();
        if (!Methods(type).SequenceEqual(Methods(replaced)))
        {
            Console.Error.WriteLine($"{args[1]} : error : {type.FullName} has other methods than expected: {string.Join("; ", Methods(replaced))}");
            return 1;
        }
    }
    else
    {
        target.Types.Add(new TypeDefinition(type.Namespace, type.Name, type.Attributes));
    }
}
if (args.Length > 3)
{
    string[] replaced = types.Select(t => t.FullName).ToArray();
    IEnumerable<string> found = from type in target.GetTypes()
                                where !replaced.Contains(type.FullName)
                                from method in type.Methods
                                where method.HasBody
                                from i in method.Body.Instructions
                                where i.Operand is MemberReference m && replaced.Contains((m as TypeReference ?? m.DeclaringType)?.FullName)
                                select type.FullName;
    string users = string.Join(',', found.Distinct().Order(StringComparer.Ordinal));
    if (users != args[3])
    {
        Console.Error.WriteLine($"{string.Join(", ", replaced)}: used by {users}, and not by {args[3]}");
        return 1;
    }
}
foreach (TypeDefinition type in types)
{
    TypeDefinition to = target.GetType(type.FullName);
    to.BaseType ??= Type(type.BaseType, null);
    foreach (FieldDefinition field in type.Fields)
    {
        to.Fields.Add(new FieldDefinition(field.Name, field.Attributes, Type(field.FieldType, null)));
    }
    foreach (MethodDefinition method in type.Methods)
    {
        MethodDefinition existing = to.Methods.FirstOrDefault(m => Same(m, method));
        if (existing == null)
        {
            existing = new MethodDefinition(method.Name, method.Attributes, Type(method.ReturnType, null)) { ImplAttributes = method.ImplAttributes };
            foreach (ParameterDefinition p in method.Parameters)
            {
                existing.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes, Type(p.ParameterType, null)));
            }
            foreach (CustomAttribute a in method.CustomAttributes.Where(a => a.AttributeType.Name == "RuntimeImportAttribute"))
            {
                var copy = new CustomAttribute(Method(a.Constructor, null));
                foreach (CustomAttributeArgument argument in a.ConstructorArguments)
                {
                    copy.ConstructorArguments.Add(new CustomAttributeArgument(Type(argument.Type, null), argument.Value));
                }
                existing.CustomAttributes.Add(copy);
            }
            to.Methods.Add(existing);
        }
        if (method.HasBody)
        {
            bodies.Add((method, existing));
        }
    }
}
foreach ((MethodDefinition from, MethodDefinition to) in bodies)
{
    var body = new MethodBody(to) { InitLocals = from.Body.InitLocals, MaxStackSize = from.Body.MaxStackSize };
    foreach (VariableDefinition v in from.Body.Variables)
    {
        body.Variables.Add(new VariableDefinition(Type(v.VariableType, to)));
    }
    var copies = new Dictionary<Instruction, Instruction>();
    foreach (Instruction i in from.Body.Instructions)
    {
        Instruction copy = Instruction.Create(OpCodes.Nop);
        copy.OpCode = i.OpCode;
        copy.Operand = i.Operand switch
        {
            MethodReference m => Method(m, to),
            FieldReference f => Field(f, to),
            TypeReference t => Type(t, to),
            VariableDefinition v => body.Variables[v.Index],
            ParameterDefinition p => to.Parameters[p.Index],
            object o => o,
            null => null,
        };
        copies.Add(i, copy);
        body.Instructions.Add(copy);
    }
    foreach (Instruction i in body.Instructions)
    {
        if (i.Operand is Instruction jump) i.Operand = copies[jump];
        else if (i.Operand is Instruction[] jumps) i.Operand = jumps.Select(j => copies[j]).ToArray();
    }
    foreach (ExceptionHandler h in from.Body.ExceptionHandlers)
    {
        Instruction At(Instruction i) => i == null ? null : copies[i];
        body.ExceptionHandlers.Add(new ExceptionHandler(h.HandlerType)
        {
            TryStart = At(h.TryStart), TryEnd = At(h.TryEnd), HandlerStart = At(h.HandlerStart), HandlerEnd = At(h.HandlerEnd),
            FilterStart = At(h.FilterStart), CatchType = h.CatchType == null ? null : Type(h.CatchType, to),
        });
    }
    to.Body = body;
}
target.Write(args[2]);
return 0;

bool Same(MethodReference a, MethodReference b) => a.Name == b.Name && a.GenericParameters.Count == b.GenericParameters.Count
    && a.Parameters.Select(p => Name(p.ParameterType)).SequenceEqual(b.Parameters.Select(p => Name(p.ParameterType)));

// Type parameters have their names in definitions and only their numbers in references.
string Name(TypeReference t) => t switch
{
    GenericParameter p => (p.Type == GenericParameterType.Method ? "!!" : "!") + p.Position,
    TypeSpecification s and not GenericInstanceType => $"{Name(s.ElementType)} {s.GetType().Name}",
    GenericInstanceType g => $"{g.ElementType.FullName}<{string.Join(',', g.GenericArguments.Select(Name))}>",
    _ => t.FullName,
};

TypeReference Type(TypeReference t, IGenericParameterProvider context) => t switch
{
    ArrayType a => new ArrayType(Type(a.ElementType, context)),
    ByReferenceType r => new ByReferenceType(Type(r.ElementType, context)),
    PointerType p => new PointerType(Type(p.ElementType, context)),
    GenericInstanceType g => Instance(g, context),
    GenericParameter p => throw new NotSupportedException($"generic code: {p.Owner}"),
    _ => (TypeReference)target.GetType(t.FullName) ?? throw new InvalidOperationException($"{t.FullName} is not in {target.Name}"),
};

TypeReference Instance(GenericInstanceType g, IGenericParameterProvider context)
{
    var result = new GenericInstanceType(Type(g.ElementType, context));
    foreach (TypeReference a in g.GenericArguments) result.GenericArguments.Add(Type(a, context));
    return result;
}

FieldReference Field(FieldReference f, IGenericParameterProvider context) =>
    target.GetType(f.DeclaringType.FullName)?.Fields.FirstOrDefault(x => x.Name == f.Name) ?? throw new InvalidOperationException($"{f.FullName} not found");

MethodReference Method(MethodReference m, IGenericParameterProvider context)
{
    MethodReference definition = m.GetElementMethod();
    MethodReference found = ((TypeDefinition)Type(m.DeclaringType, context)).Methods.FirstOrDefault(x => Same(x, definition))
        ?? throw new InvalidOperationException($"{m.FullName} not found");
    if (m is not GenericInstanceMethod g) return found;
    var result = new GenericInstanceMethod(found);
    foreach (TypeReference a in g.GenericArguments) result.GenericArguments.Add(Type(a, context));
    return result;
}
