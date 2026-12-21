// Emit tests for tsc/internal/transformers/jsxtransforms/jsx.go (Go has no tests for this package). The expected
// outputs were produced by tsgo v7.1.2 itself: parse -> NewTypeEraserTransformer -> NewJSXTransformer (with the
// checker's EmitResolver) -> printer with LF newlines, in a scratch copy of the reference module.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Tests.Parsing;
using TsSharp.Tests.Printing;
using TsSharp.Transformers;
using TsSharp.Transformers.JsxTransforms;
using TsSharp.Transformers.TsTransforms;
using Xunit;

namespace TsSharp.Tests.Transformers;

public class JsxTransformsTests
{
    public static TheoryData<string, string, string, string> Cases => new()
    {
        { "React/Element", "React", "<div className=\"a\">hi</div>;", "React.createElement(\"div\", { className: \"a\" }, \"hi\");" },
        { "React/SelfClosing", "React", "<br />;", "React.createElement(\"br\", null);" },
        { "React/Component", "React", "<Foo bar={1} baz />;", "React.createElement(Foo, { bar: 1, baz: true });" },
        { "React/MemberTag", "React", "<a.b.c x=\"y\" />;", "React.createElement(a.b.c, { x: \"y\" });" },
        { "React/NamespacedTagAndAttr", "React", "<svg:rect xlink:href=\"#a\" />;", "React.createElement(\"svg:rect\", { \"xlink:href\": \"#a\" });" },
        { "React/DashedAttr", "React", "<div data-foo=\"1\" aria-label='x' />;", "React.createElement(\"div\", { \"data-foo\": \"1\", \"aria-label\": 'x' });" },
        { "React/Spread", "React", "<div {...props} a=\"1\" />;", "React.createElement(\"div\", { ...props, a: \"1\" });" },
        { "React/SpreadObjectLiteral", "React", "<div {...{ a: 1, ...b }} c={2} />;", "React.createElement(\"div\", { a: 1, ...b, c: 2 });" },
        { "React/SpreadProto", "React", "<div {...{ __proto__: null, a: 1 }} />;", "React.createElement(\"div\", { ...{ __proto__: null, a: 1 } });" },
        { "React/KeyAfterSpread", "React", "<div {...props} key=\"k\" />;", "React.createElement(\"div\", { ...props, key: \"k\" });" },
        { "React/Key", "React", "<div key=\"k\" a=\"1\">x</div>;", "React.createElement(\"div\", { key: \"k\", a: \"1\" }, \"x\");" },
        { "React/Fragment", "React", "<><a /><b /></>;", "React.createElement(React.Fragment, null,\n    React.createElement(\"a\", null),\n    React.createElement(\"b\", null));" },
        { "React/EmptyFragment", "React", "<></>;", "React.createElement(React.Fragment, null);" },
        { "React/Children", "React", "<div>\n    <span>one</span>\n    {two}\n    three\n</div>;", "React.createElement(\"div\", null,\n    React.createElement(\"span\", null, \"one\"),\n    two,\n    \"three\");" },
        { "React/SpreadChild", "React", "<div>{...items}</div>;", "React.createElement(\"div\", null, ...items);" },
        { "React/Entities", "React", "<div title=\"&quot;a&amp;b&quot;\">&lt;&#65;&#x42;&nbsp;&copy;&bogus;&#xD800;&</div>;", "React.createElement(\"div\", { title: \"\\\"a&b\\\"\" }, \"<AB\\u00A0\\u00A9&bogus;\\uD800&\");" },
        { "React/Whitespace", "React", "<div>   leading\n      middle line   \n   trailing   </div>;", "React.createElement(\"div\", null, \"   leading middle line trailing   \");" },
        { "React/OnlyWhitespace", "React", "<div>\n\n</div>;", "React.createElement(\"div\", null);" },
        { "React/NestedAttrElement", "React", "<Foo render=<b /> />;", "React.createElement(Foo, { render: React.createElement(\"b\", null) });" },
        { "React/ExpressionAttr", "React", "<div onClick={() => <i />}>{cond ? <a /> : null}</div>;", "React.createElement(\"div\", { onClick: () => React.createElement(\"i\", null) }, cond ? React.createElement(\"a\", null) : null);" },
        { "React/EmptyExpression", "React", "<div>{/* c */}</div>;", "React.createElement(\"div\", null);" },
        { "React/Unicode", "React", "<div>h\u00E9llo \U0001F600 w\u00F6rld</div>;", "React.createElement(\"div\", null, \"h\\u00E9llo \\uD83D\\uDE00 w\\u00F6rld\");" },
        { "ReactES2015/Element", "ReactES2015", "<div className=\"a\">hi</div>;", "React.createElement(\"div\", { className: \"a\" }, \"hi\");" },
        { "ReactES2015/SelfClosing", "ReactES2015", "<br />;", "React.createElement(\"br\", null);" },
        { "ReactES2015/Component", "ReactES2015", "<Foo bar={1} baz />;", "React.createElement(Foo, { bar: 1, baz: true });" },
        { "ReactES2015/MemberTag", "ReactES2015", "<a.b.c x=\"y\" />;", "React.createElement(a.b.c, { x: \"y\" });" },
        { "ReactES2015/NamespacedTagAndAttr", "ReactES2015", "<svg:rect xlink:href=\"#a\" />;", "React.createElement(\"svg:rect\", { \"xlink:href\": \"#a\" });" },
        { "ReactES2015/DashedAttr", "ReactES2015", "<div data-foo=\"1\" aria-label='x' />;", "React.createElement(\"div\", { \"data-foo\": \"1\", \"aria-label\": 'x' });" },
        { "ReactES2015/Spread", "ReactES2015", "<div {...props} a=\"1\" />;", "React.createElement(\"div\", Object.assign({}, props, { a: \"1\" }));" },
        { "ReactES2015/SpreadObjectLiteral", "ReactES2015", "<div {...{ a: 1, ...b }} c={2} />;", "React.createElement(\"div\", Object.assign({ a: 1 }, b, { c: 2 }));" },
        { "ReactES2015/SpreadProto", "ReactES2015", "<div {...{ __proto__: null, a: 1 }} />;", "React.createElement(\"div\", { __proto__: null, a: 1 });" },
        { "ReactES2015/KeyAfterSpread", "ReactES2015", "<div {...props} key=\"k\" />;", "React.createElement(\"div\", Object.assign({}, props, { key: \"k\" }));" },
        { "ReactES2015/Key", "ReactES2015", "<div key=\"k\" a=\"1\">x</div>;", "React.createElement(\"div\", { key: \"k\", a: \"1\" }, \"x\");" },
        { "ReactES2015/Fragment", "ReactES2015", "<><a /><b /></>;", "React.createElement(React.Fragment, null,\n    React.createElement(\"a\", null),\n    React.createElement(\"b\", null));" },
        { "ReactES2015/EmptyFragment", "ReactES2015", "<></>;", "React.createElement(React.Fragment, null);" },
        { "ReactES2015/Children", "ReactES2015", "<div>\n    <span>one</span>\n    {two}\n    three\n</div>;", "React.createElement(\"div\", null,\n    React.createElement(\"span\", null, \"one\"),\n    two,\n    \"three\");" },
        { "ReactES2015/SpreadChild", "ReactES2015", "<div>{...items}</div>;", "React.createElement(\"div\", null, ...items);" },
        { "ReactES2015/Entities", "ReactES2015", "<div title=\"&quot;a&amp;b&quot;\">&lt;&#65;&#x42;&nbsp;&copy;&bogus;&#xD800;&</div>;", "React.createElement(\"div\", { title: \"\\\"a&b\\\"\" }, \"<AB\\u00A0\\u00A9&bogus;\\uD800&\");" },
        { "ReactES2015/Whitespace", "ReactES2015", "<div>   leading\n      middle line   \n   trailing   </div>;", "React.createElement(\"div\", null, \"   leading middle line trailing   \");" },
        { "ReactES2015/OnlyWhitespace", "ReactES2015", "<div>\n\n</div>;", "React.createElement(\"div\", null);" },
        { "ReactES2015/NestedAttrElement", "ReactES2015", "<Foo render=<b /> />;", "React.createElement(Foo, { render: React.createElement(\"b\", null) });" },
        { "ReactES2015/ExpressionAttr", "ReactES2015", "<div onClick={() => <i />}>{cond ? <a /> : null}</div>;", "React.createElement(\"div\", { onClick: () => React.createElement(\"i\", null) }, cond ? React.createElement(\"a\", null) : null);" },
        { "ReactES2015/EmptyExpression", "ReactES2015", "<div>{/* c */}</div>;", "React.createElement(\"div\", null);" },
        { "ReactES2015/Unicode", "ReactES2015", "<div>h\u00E9llo \U0001F600 w\u00F6rld</div>;", "React.createElement(\"div\", null, \"h\\u00E9llo \\uD83D\\uDE00 w\\u00F6rld\");" },
        { "ReactJSX/Element", "ReactJSX", "<div className=\"a\">hi</div>;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { className: \"a\", children: \"hi\" });\nexport {};" },
        { "ReactJSX/SelfClosing", "ReactJSX", "<br />;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"br\", {});\nexport {};" },
        { "ReactJSX/Component", "ReactJSX", "<Foo bar={1} baz />;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(Foo, { bar: 1, baz: true });\nexport {};" },
        { "ReactJSX/MemberTag", "ReactJSX", "<a.b.c x=\"y\" />;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(a.b.c, { x: \"y\" });\nexport {};" },
        { "ReactJSX/NamespacedTagAndAttr", "ReactJSX", "<svg:rect xlink:href=\"#a\" />;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"svg:rect\", { \"xlink:href\": \"#a\" });\nexport {};" },
        { "ReactJSX/DashedAttr", "ReactJSX", "<div data-foo=\"1\" aria-label='x' />;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { \"data-foo\": \"1\", \"aria-label\": 'x' });\nexport {};" },
        { "ReactJSX/Spread", "ReactJSX", "<div {...props} a=\"1\" />;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { ...props, a: \"1\" });\nexport {};" },
        { "ReactJSX/SpreadObjectLiteral", "ReactJSX", "<div {...{ a: 1, ...b }} c={2} />;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { a: 1, ...b, c: 2 });\nexport {};" },
        { "ReactJSX/SpreadProto", "ReactJSX", "<div {...{ __proto__: null, a: 1 }} />;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { ...{ __proto__: null, a: 1 } });\nexport {};" },
        { "ReactJSX/KeyAfterSpread", "ReactJSX", "<div {...props} key=\"k\" />;\nexport {};", "import { createElement as _createElement } from \"react\";\n_createElement(\"div\", { ...props, key: \"k\" });\nexport {};" },
        { "ReactJSX/Key", "ReactJSX", "<div key=\"k\" a=\"1\">x</div>;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { a: \"1\", children: \"x\" }, \"k\");\nexport {};" },
        { "ReactJSX/Fragment", "ReactJSX", "<><a /><b /></>;\nexport {};", "import { Fragment as _Fragment, jsx as _jsx, jsxs as _jsxs } from \"react/jsx-runtime\";\n_jsxs(_Fragment, { children: [_jsx(\"a\", {}), _jsx(\"b\", {})] });\nexport {};" },
        { "ReactJSX/EmptyFragment", "ReactJSX", "<></>;\nexport {};", "import { Fragment as _Fragment, jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(_Fragment, {});\nexport {};" },
        { "ReactJSX/Children", "ReactJSX", "<div>\n    <span>one</span>\n    {two}\n    three\n</div>;\nexport {};", "import { jsx as _jsx, jsxs as _jsxs } from \"react/jsx-runtime\";\n_jsxs(\"div\", { children: [_jsx(\"span\", { children: \"one\" }), two, \"three\"] });\nexport {};" },
        { "ReactJSX/SpreadChild", "ReactJSX", "<div>{...items}</div>;\nexport {};", "import { jsxs as _jsxs } from \"react/jsx-runtime\";\n_jsxs(\"div\", { children: [...items] });\nexport {};" },
        { "ReactJSX/Entities", "ReactJSX", "<div title=\"&quot;a&amp;b&quot;\">&lt;&#65;&#x42;&nbsp;&copy;&bogus;&#xD800;&</div>;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { title: \"\\\"a&b\\\"\", children: \"<AB\\u00A0\\u00A9&bogus;\\uD800&\" });\nexport {};" },
        { "ReactJSX/Whitespace", "ReactJSX", "<div>   leading\n      middle line   \n   trailing   </div>;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { children: \"   leading middle line trailing   \" });\nexport {};" },
        { "ReactJSX/OnlyWhitespace", "ReactJSX", "<div>\n\n</div>;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", {});\nexport {};" },
        { "ReactJSX/NestedAttrElement", "ReactJSX", "<Foo render=<b /> />;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(Foo, { render: _jsx(\"b\", {}) });\nexport {};" },
        { "ReactJSX/ExpressionAttr", "ReactJSX", "<div onClick={() => <i />}>{cond ? <a /> : null}</div>;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { onClick: () => _jsx(\"i\", {}), children: cond ? _jsx(\"a\", {}) : null });\nexport {};" },
        { "ReactJSX/EmptyExpression", "ReactJSX", "<div>{/* c */}</div>;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", {});\nexport {};" },
        { "ReactJSX/Unicode", "ReactJSX", "<div>h\u00E9llo \U0001F600 w\u00F6rld</div>;\nexport {};", "import { jsx as _jsx } from \"react/jsx-runtime\";\n_jsx(\"div\", { children: \"h\\u00E9llo \\uD83D\\uDE00 w\\u00F6rld\" });\nexport {};" },
        { "ReactJSXScript/Element", "ReactJSXScript", "<div className=\"a\">hi</div>;", "_jsx(\"div\", { className: \"a\", children: \"hi\" });" },
        { "ReactJSXScript/SelfClosing", "ReactJSXScript", "<br />;", "_jsx(\"br\", {});" },
        { "ReactJSXScript/Component", "ReactJSXScript", "<Foo bar={1} baz />;", "_jsx(Foo, { bar: 1, baz: true });" },
        { "ReactJSXScript/MemberTag", "ReactJSXScript", "<a.b.c x=\"y\" />;", "_jsx(a.b.c, { x: \"y\" });" },
        { "ReactJSXScript/NamespacedTagAndAttr", "ReactJSXScript", "<svg:rect xlink:href=\"#a\" />;", "_jsx(\"svg:rect\", { \"xlink:href\": \"#a\" });" },
        { "ReactJSXScript/DashedAttr", "ReactJSXScript", "<div data-foo=\"1\" aria-label='x' />;", "_jsx(\"div\", { \"data-foo\": \"1\", \"aria-label\": 'x' });" },
        { "ReactJSXScript/Spread", "ReactJSXScript", "<div {...props} a=\"1\" />;", "_jsx(\"div\", { ...props, a: \"1\" });" },
        { "ReactJSXScript/SpreadObjectLiteral", "ReactJSXScript", "<div {...{ a: 1, ...b }} c={2} />;", "_jsx(\"div\", { a: 1, ...b, c: 2 });" },
        { "ReactJSXScript/SpreadProto", "ReactJSXScript", "<div {...{ __proto__: null, a: 1 }} />;", "_jsx(\"div\", { ...{ __proto__: null, a: 1 } });" },
        { "ReactJSXScript/KeyAfterSpread", "ReactJSXScript", "<div {...props} key=\"k\" />;", "_createElement(\"div\", { ...props, key: \"k\" });" },
        { "ReactJSXScript/Key", "ReactJSXScript", "<div key=\"k\" a=\"1\">x</div>;", "_jsx(\"div\", { a: \"1\", children: \"x\" }, \"k\");" },
        { "ReactJSXScript/Fragment", "ReactJSXScript", "<><a /><b /></>;", "_jsxs(_Fragment, { children: [_jsx(\"a\", {}), _jsx(\"b\", {})] });" },
        { "ReactJSXScript/EmptyFragment", "ReactJSXScript", "<></>;", "_jsx(_Fragment, {});" },
        { "ReactJSXScript/Children", "ReactJSXScript", "<div>\n    <span>one</span>\n    {two}\n    three\n</div>;", "_jsxs(\"div\", { children: [_jsx(\"span\", { children: \"one\" }), two, \"three\"] });" },
        { "ReactJSXScript/SpreadChild", "ReactJSXScript", "<div>{...items}</div>;", "_jsxs(\"div\", { children: [...items] });" },
        { "ReactJSXScript/Entities", "ReactJSXScript", "<div title=\"&quot;a&amp;b&quot;\">&lt;&#65;&#x42;&nbsp;&copy;&bogus;&#xD800;&</div>;", "_jsx(\"div\", { title: \"\\\"a&b\\\"\", children: \"<AB\\u00A0\\u00A9&bogus;\\uD800&\" });" },
        { "ReactJSXScript/Whitespace", "ReactJSXScript", "<div>   leading\n      middle line   \n   trailing   </div>;", "_jsx(\"div\", { children: \"   leading middle line trailing   \" });" },
        { "ReactJSXScript/OnlyWhitespace", "ReactJSXScript", "<div>\n\n</div>;", "_jsx(\"div\", {});" },
        { "ReactJSXScript/NestedAttrElement", "ReactJSXScript", "<Foo render=<b /> />;", "_jsx(Foo, { render: _jsx(\"b\", {}) });" },
        { "ReactJSXScript/ExpressionAttr", "ReactJSXScript", "<div onClick={() => <i />}>{cond ? <a /> : null}</div>;", "_jsx(\"div\", { onClick: () => _jsx(\"i\", {}), children: cond ? _jsx(\"a\", {}) : null });" },
        { "ReactJSXScript/EmptyExpression", "ReactJSXScript", "<div>{/* c */}</div>;", "_jsx(\"div\", {});" },
        { "ReactJSXScript/Unicode", "ReactJSXScript", "<div>h\u00E9llo \U0001F600 w\u00F6rld</div>;", "_jsx(\"div\", { children: \"h\\u00E9llo \\uD83D\\uDE00 w\\u00F6rld\" });" },
        { "ReactJSXDev/Element", "ReactJSXDev", "<div className=\"a\">hi</div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { className: \"a\", children: \"hi\" }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/SelfClosing", "ReactJSXDev", "<br />;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"br\", {}, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/Component", "ReactJSXDev", "<Foo bar={1} baz />;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(Foo, { bar: 1, baz: true }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/MemberTag", "ReactJSXDev", "<a.b.c x=\"y\" />;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(a.b.c, { x: \"y\" }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/NamespacedTagAndAttr", "ReactJSXDev", "<svg:rect xlink:href=\"#a\" />;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"svg:rect\", { \"xlink:href\": \"#a\" }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/DashedAttr", "ReactJSXDev", "<div data-foo=\"1\" aria-label='x' />;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { \"data-foo\": \"1\", \"aria-label\": 'x' }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/Spread", "ReactJSXDev", "<div {...props} a=\"1\" />;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { ...props, a: \"1\" }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/SpreadObjectLiteral", "ReactJSXDev", "<div {...{ a: 1, ...b }} c={2} />;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { a: 1, ...b, c: 2 }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/SpreadProto", "ReactJSXDev", "<div {...{ __proto__: null, a: 1 }} />;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { ...{ __proto__: null, a: 1 } }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/KeyAfterSpread", "ReactJSXDev", "<div {...props} key=\"k\" />;\nexport {};", "import { createElement as _createElement } from \"react\";\n_createElement(\"div\", { ...props, key: \"k\" });\nexport {};" },
        { "ReactJSXDev/Key", "ReactJSXDev", "<div key=\"k\" a=\"1\">x</div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { a: \"1\", children: \"x\" }, \"k\", false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/Fragment", "ReactJSXDev", "<><a /><b /></>;\nexport {};", "import { Fragment as _Fragment, jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(_Fragment, { children: [_jsxDEV(\"a\", {}, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 3 }, this), _jsxDEV(\"b\", {}, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 8 }, this)] }, void 0, true, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/EmptyFragment", "ReactJSXDev", "<></>;\nexport {};", "import { Fragment as _Fragment, jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(_Fragment, {}, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/Children", "ReactJSXDev", "<div>\n    <span>one</span>\n    {two}\n    three\n</div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { children: [_jsxDEV(\"span\", { children: \"one\" }, void 0, false, { fileName: _jsxFileName, lineNumber: 2, columnNumber: 5 }, this), two, \"three\"] }, void 0, true, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/SpreadChild", "ReactJSXDev", "<div>{...items}</div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { children: [...items] }, void 0, true, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/Entities", "ReactJSXDev", "<div title=\"&quot;a&amp;b&quot;\">&lt;&#65;&#x42;&nbsp;&copy;&bogus;&#xD800;&</div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { title: \"\\\"a&b\\\"\", children: \"<AB\\u00A0\\u00A9&bogus;\\uD800&\" }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/Whitespace", "ReactJSXDev", "<div>   leading\n      middle line   \n   trailing   </div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { children: \"   leading middle line trailing   \" }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/OnlyWhitespace", "ReactJSXDev", "<div>\n\n</div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", {}, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/NestedAttrElement", "ReactJSXDev", "<Foo render=<b /> />;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(Foo, { render: _jsxDEV(\"b\", {}, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 13 }, this) }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/ExpressionAttr", "ReactJSXDev", "<div onClick={() => <i />}>{cond ? <a /> : null}</div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { onClick: () => _jsxDEV(\"i\", {}, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 21 }, this), children: cond ? _jsxDEV(\"a\", {}, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 36 }, this) : null }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/EmptyExpression", "ReactJSXDev", "<div>{/* c */}</div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", {}, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
        { "ReactJSXDev/Unicode", "ReactJSXDev", "<div>h\u00E9llo \U0001F600 w\u00F6rld</div>;\nexport {};", "import { jsxDEV as _jsxDEV } from \"react/jsx-dev-runtime\";\nconst _jsxFileName = \"/main.tsx\";\n_jsxDEV(\"div\", { children: \"h\\u00E9llo \\uD83D\\uDE00 w\\u00F6rld\" }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 1 }, this);\nexport {};" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void JSXTransformer(string name, string mode, string input, string output)
    {
        _ = name;
        var compilerOptions = new CompilerOptions { Module = ModuleKind.ESNext };
        switch (mode)
        {
            case "React":
                compilerOptions.Jsx = JsxEmit.React;
                compilerOptions.Target = ScriptTarget.ESNext;
                break;
            case "ReactES2015":
                compilerOptions.Jsx = JsxEmit.React;
                compilerOptions.Target = ScriptTarget.ES2015;
                break;
            case "ReactJSX":
            case "ReactJSXScript":
                compilerOptions.Jsx = JsxEmit.ReactJSX;
                compilerOptions.Target = ScriptTarget.ESNext;
                break;
            case "ReactJSXDev":
                compilerOptions.Jsx = JsxEmit.ReactJSXDev;
                compilerOptions.Target = ScriptTarget.ESNext;
                break;
        }
        var file = ParseTestUtil.ParseTypeScript(input, true /*jsx*/);
        ParseTestUtil.CheckDiagnostics(file);
        var emitContext = PrinterUtil.NewEmitContext();
        var emitResolver = new FakeEmitResolver(emitContext);
        var opts = new TransformOptions { CompilerOptions = compilerOptions, Context = emitContext, EmitResolver = emitResolver, Resolver = emitResolver };
        file = TsTransformsUtil.NewTypeEraserTransformer(opts).TransformSourceFile(file);
        file = JsxTransformsUtil.NewJSXTransformer(opts).TransformSourceFile(file);
        EmitTestUtil.CheckEmit(emitContext, file, output);
    }
}
