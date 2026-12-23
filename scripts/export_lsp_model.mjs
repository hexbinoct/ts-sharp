// Runs inside a temporary copy of the reference checkout's tools/scripts/lsp (see sync_lsp_model.py), next to a
// generate.mts that additionally exports its internals. Lets that generator patch the official meta-model and resolve
// every type to its Go type, then writes the result as the data file that tools/TsSharp.Generators reads.
import fs from "node:fs";
import * as g from "./generate.mts";

const out = process.argv[2];

// generateCode also fills typeInfo (unions, literals) as a side effect; the order is that of the Go file.
g.collectTypeDefinitions();
g.generateCode();
const { model, typeInfo } = g;

const goType = type => {
    const resolved = g.resolveType(type);
    return (resolved.needsPointer ? "*" : "") + resolved.name;
};

const property = p => {
    const type = g.resolveType(p.type);
    const nilable = p.optional || type.needsPointer || type.name.startsWith("[]") || type.name.startsWith("map[") || !!p.omitzeroValue;
    return {
        name: p.name,
        field: g.goFieldName(p),
        go: ((p.optional || type.needsPointer) && !p.omitzeroValue ? "*" : "") + type.name,
        ...(p.optional ? { optional: true } : {}),
        ...(p.omitzeroValue ? { omitzero: true } : {}),
        ...(nilable && (g.typeCanBeNull(p.type) || p.omitzeroValue) ? { nullable: true } : {}),
        type: p.type,
        ...(p.documentation ? { doc: p.documentation } : {}),
    };
};

const structures = model.structures.map(s => ({
    name: s.name,
    ...(typeInfo.types.get(s.name).needsPointer ? {} : { value: true }),
    ...(s.documentation ? { doc: s.documentation } : {}),
    properties: s.properties.map(property),
}));

const enumerations = model.enumerations.map(e => ({
    name: e.name,
    type: e.type.name,
    ...(e.documentation ? { doc: e.documentation } : {}),
    values: e.values.map(v => ({ name: v.name, value: v.value, ...(v.documentation ? { doc: v.documentation } : {}) })),
}));

const method = m => {
    const id = g.methodNameIdentifier(m.method);
    let response;
    if ("result" in m) {
        response = {
            response: m.typeName?.endsWith("Request") ? m.typeName.replace(/Request$/, "Response") : `${id}Response`,
            result: m.result.kind === "base" && m.result.name === "null" ? "Null" : goType(m.result),
        };
    }
    return {
        method: m.method,
        id,
        direction: m.messageDirection,
        params: m.params ? goType(m.params) : "NoParams",
        ...response,
        ...(m.documentation ? { doc: m.documentation } : {}),
    };
};

// How a union is decoded: the same decisions as generateUnionType in generate.mts, which prints them as Go code.
const structureOf = arm => arm.originalType.kind === "reference" ? model.structures.find(s => s.name === arm.originalType.name) : undefined;
const requiredCount = arm => structureOf(arm)?.properties.filter(p => !p.optional && !p.omitzeroValue).length ?? 0;

// Tells several arms of the same JSON kind apart.
const chooseArm = arms => {
    if (arms.length === 1) return { only: arms[0].fieldName };
    const discriminator = g.findDiscriminatorField(arms);
    if (discriminator) {
        if (discriminator.unmapped.length > 1 || !arms.every(structureOf)) throw new Error("a discriminator that Go does not stream: not supported");
        return {
            discriminator: discriminator.fieldName,
            cases: [...discriminator.mapping].map(([value, arm]) => ({ value, arm: arm.fieldName })),
            ...(discriminator.unmapped.length ? { otherwise: discriminator.unmapped[0].fieldName } : {}),
        };
    }
    const cases = [];
    let rest = arms;
    while (rest.length > 1) {
        const presence = g.findPresenceDiscriminator(rest);
        if (!presence) break;
        cases.push(...presence.checks.map(c => ({ key: c.jsonFieldName, arm: c.entry.fieldName })));
        rest = presence.unmapped;
    }
    return {
        ...(cases.length ? { cases } : {}),
        ...(cases.length && rest.length === 1 ? { otherwise: rest[0].fieldName } : rest.length ? { attempt: rest.map(a => a.fieldName) } : {}),
    };
};

const dispatch = (arms, nullable) => {
    const kinds = Map.groupBy(arms, a => a.kind ?? "");
    for (const group of kinds.values()) group.sort((a, b) => requiredCount(b) - requiredCount(a));
    if (kinds.has("") || kinds.size + (nullable ? 1 : 0) < 2) return { value: chooseArm([...kinds.values()].flat()) };
    return { kinds: Object.fromEntries([...kinds].map(([kind, group]) => [kind, chooseArm(group)])) };
};

const unions = [...typeInfo.unionTypes].map(([name, members]) => {
    const seen = new Set();
    const arms = [];
    for (const m of members) {
        const go = g.resolveType(m.type).name;
        if (seen.has(go)) continue;
        seen.add(go);
        arms.push({ name: g.titleCase(m.name), go, ...(g.jsonKindForType(m.type) ? { kind: g.jsonKindForType(m.type) } : {}), type: m.type });
    }
    const nullable = members.some(m => m.containedNull);
    const entries = arms.map(a => ({ fieldName: a.name, typeName: a.go, originalType: a.type, kind: a.kind }));
    return { name, ...(nullable ? { nullable } : {}), arms, dispatch: dispatch(entries, nullable) };
});

const data = {
    metaModelVersion: model.metaData.version,
    structures,
    enumerations,
    requests: model.requests.map(method),
    notifications: model.notifications.map(method),
    registrations: g.registrationMethods.map(r => ({ method: r.registrationMethod, id: r.fieldName, options: r.optionsTypeName, ...(r.isRegistrationOnly ? { registrationOnly: true } : {}) })),
    aliases: g.customTypeAliases.map(a => ({ name: a.name, go: goType(a.type) })),
    unions,
    literals: [...typeInfo.literalTypes].map(([value, name]) => ({ name, value })),
    compare: [...g.compareStructures],
};

// One line per entry, so that an upstream change shows up as a readable diff.
const lines = Object.entries(data).map(([key, value]) =>
    Array.isArray(value)
        ? `${JSON.stringify(key)}: [\n${value.map(v => JSON.stringify(v)).join(",\n")}\n]`
        : `${JSON.stringify(key)}: ${JSON.stringify(value)}`
);
fs.writeFileSync(out, `{\n${lines.join(",\n")}\n}\n`);
console.log(`structures ${structures.length}, enumerations ${enumerations.length}, requests ${data.requests.length}, notifications ${data.notifications.length}, unions ${unions.length}`);
