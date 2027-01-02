using Fumilume.Models;
using Fumilume.Services;

namespace Fumilume.Tests;

public sealed class DocumentFormattingServiceTests
{
    [Theory]
    [InlineData("http://example.com/a.png")]
    [InlineData("https://example.com/a.png")]
    [InlineData("//example.com/a.png")]
    public void CssUrlsAreNotLineComments(string url)
    {
        var result = DocumentFormattingService.Format("style.CSS",
            $".image {{\nbackground: url({url}); /* }} */\n}}", "\n",
            2, true);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.Equal($".image {{\n  background: url({url}); /* }} */\n}}", result.Text);
    }

    [Fact]
    public void JsonUsesConfiguredSpacesAndPreservesTheNewLine()
    {
        var result = DocumentFormattingService.Format(
            @"C:\tmp\settings.json",
            "{\"name\":\"Fumilume\",\"items\":[1,2]}\r\n",
            DocumentNewLines.CrLf,
            indentationSize: 2,
            convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.Equal(
            "{\r\n  \"name\": \"Fumilume\",\r\n  \"items\": [\r\n    1,\r\n    2\r\n  ]\r\n}\r\n",
            result.Text);
    }

    [Fact]
    public void XmlKeepsTheDeclaredDocumentEncoding()
    {
        var result = DocumentFormattingService.Format(
            @"C:\tmp\view.axaml",
            "<?xml version=\"1.0\" encoding=\"utf-16\"?><Root><Child Value=\"1\" /></Root>",
            DocumentNewLines.Lf,
            indentationSize: 4,
            convertTabsToSpaces: false);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-16\"?>\n", result.Text);
        Assert.Contains("\n\t<Child Value=\"1\" />\n", result.Text);
    }

    [Fact]
    public void BraceLanguageIgnoresBracesInsideStringsAndComments()
    {
        const string source = "class Sample\n{\nvoid Write(\nstring value)\n{\n// } はコメント\nConsole.WriteLine(\"{value}\");\n}\n}";

        var result = DocumentFormattingService.Format(
            @"C:\tmp\Sample.cs",
            source,
            DocumentNewLines.Lf,
            indentationSize: 4,
            convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.Equal(
            "class Sample\n{\n    void Write(\n        string value)\n    {\n        // } はコメント\n        Console.WriteLine(\"{value}\");\n    }\n}",
            result.Text);
    }

    private static DocumentFormatResult FormatCSharp(string source)
        => DocumentFormattingService.Format(@"C:\tmp\Sample.cs", source, DocumentNewLines.Lf,
            indentationSize: 4, convertTabsToSpaces: true);

    [Theory]
    [InlineData("class A\n{\nvar a = @\"{\n\";\nvar b = 1;\n}", "class A\n{\n    var a = @\"{\n\";\n    var b = 1;\n}")]
    [InlineData("class A\n{\nvar a = '{';\nvar b = 1;\n}", "class A\n{\n    var a = '{';\n    var b = 1;\n}")]
    [InlineData("class A\n{\nvar a = '\\'';\nvar b = \"}\";\n}", "class A\n{\n    var a = '\\'';\n    var b = \"}\";\n}")]
    [InlineData("class A\n{\nvar a = \"\"\"\n{\n\"\"\";\nvar b = 1;\n}", "class A\n{\n    var a = \"\"\"\n{\n\"\"\";\n    var b = 1;\n}")]
    [InlineData("class A\n{\n/* {\n*/\nvar b = 1;\n}", "class A\n{\n    /* {\n    */\n    var b = 1;\n}")]
    public void BracesInsideVerbatimRawCharAndBlockCommentLiteralsDoNotChangeTheIndentDepth(string source, string expected)
    {
        var result = FormatCSharp(source);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.Equal(expected, result.Text);
    }

    private static DocumentFormatResult FormatWithTwoSpaces(string fileName, string source)
        => DocumentFormattingService.Format(fileName, source, DocumentNewLines.Lf,
            indentationSize: 2, convertTabsToSpaces: true);

    private static void AssertFormats(string fileName, string source, string expected)
    {
        var result = FormatWithTwoSpaces(fileName, source);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
        Assert.Equal(expected, result.Text);
        Assert.Equal(expected, FormatWithTwoSpaces(fileName, result.Text!).Text);
    }

    [Theory]
    [InlineData("<r a=\"&#10;&#9;&#13;\"><c>&#13;&#233;</c></r>", "<r a=\"&#10;&#9;&#13;\">\n  <c>&#13;&#233;</c>\n</r>")]
    [InlineData("<r><p>Hello <b>World</b> <i>x</i></p></r>", "<r>\n  <p>Hello <b>World</b> <i>x</i></p>\n</r>")]
    [InlineData("<r><sep> </sep><e></e><n>\n</n></r>", "<r>\n  <sep> </sep>\n  <e></e>\n  <n>\n</n>\n</r>")]
    [InlineData("<p>\n<b>a</b> <i>b</i>\n<u>c</u>\n</p>", "<p>\n<b>a</b> <i>b</i>\n<u>c</u>\n</p>")]
    [InlineData("<p>Hello <b>\n <i>a</i>\n <u>b</u>\n</b></p>", "<p>Hello <b>\n <i>a</i>\n <u>b</u>\n</b></p>")]
    [InlineData("<r><c><![CDATA[\n]]></c><d>\n<![CDATA[x]]>\n</d></r>", "<r>\n  <c><![CDATA[\n]]></c>\n  <d>\n<![CDATA[x]]>\n</d>\n</r>")]
    [InlineData("<r><p xml:space=\"preserve\">\n<q xml:space=\"default\">\n<a/>\n</q>\n</p></r>", "<r>\n  <p xml:space=\"preserve\">\n<q xml:space=\"default\">\n<a/>\n</q>\n</p>\n</r>")]
    [InlineData("<?xml version='1.0'?><!--c--><x:r xmlns:x='urn:x'\n   x:a='&lt;>\"'><?pi d?><x:e/>\n</x:r>", "<?xml version='1.0'?>\n<!--c-->\n<x:r xmlns:x='urn:x'\n   x:a='&lt;>\"'>\n  <?pi d?>\n  <x:e/>\n</x:r>")]
    [InlineData("<r>\n      <e a=\"😀\">😀</e>\n</r>", "<r>\n  <e a=\"😀\">😀</e>\n</r>")]
    public void XmlChangesOnlyInsignificantWhitespace(string source, string expected)
        => AssertFormats("a.xml", source, expected);

    [Theory]
    [InlineData("a.axaml", "<TextBlock><Run>a</Run><Run>b</Run></TextBlock>", "<TextBlock><Run>a</Run><Run>b</Run></TextBlock>")]
    [InlineData("a.axaml", "<Panel><TextBlock><Bold>a</Bold>\n<Run>b</Run><LineBreak/></TextBlock></Panel>", "<Panel>\n  <TextBlock><Bold>a</Bold>\n    <Run>b</Run><LineBreak/></TextBlock>\n</Panel>")]
    [InlineData("a.xaml", "<P><Run/><!--c--><Run/></P>", "<P><Run/><!--c--><Run/></P>")]
    [InlineData("a.xaml", "<P xmlns:l='u'><l:A/><l:B/></P>", "<P xmlns:l='u'><l:A/><l:B/></P>")]
    [InlineData("a.xml", "<S xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Span.Inlines><Image/><Image/></Span.Inlines></S>", "<S xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>\n  <Span.Inlines><Image/><Image/></Span.Inlines>\n</S>")]
    [InlineData("a.svg", "<svg><g><text><tspan>a</tspan><tspan>b</tspan></text></g></svg>", "<svg>\n  <g>\n    <text><tspan>a</tspan><tspan>b</tspan></text>\n  </g>\n</svg>")]
    [InlineData("a.xml", "<svg xmlns='http://www.w3.org/2000/svg'><foreignObject><b/><i/></foreignObject></svg>", "<svg xmlns='http://www.w3.org/2000/svg'>\n  <foreignObject><b/><i/></foreignObject>\n</svg>")]
    [InlineData("a.xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><b>a</b><i>b</i></body></html>", "<html xmlns='http://www.w3.org/1999/xhtml'>\n  <body><b>a</b><i>b</i></body>\n</html>")]
    [InlineData("a.xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><pre>\n<b/>\n</pre></body></html>", "<html xmlns='http://www.w3.org/1999/xhtml'>\n  <body><pre>\n<b/>\n</pre></body>\n</html>")]
    [InlineData("a.xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><textarea>\n<b/>\n</textarea></body></html>", "<html xmlns='http://www.w3.org/1999/xhtml'>\n  <body><textarea>\n<b/>\n</textarea></body>\n</html>")]
    [InlineData("a.xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><script>\n<b/>\n</script></body></html>", "<html xmlns='http://www.w3.org/1999/xhtml'>\n  <body><script>\n<b/>\n</script></body>\n</html>")]
    [InlineData("a.xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><style>\n<b/>\n</style></body></html>", "<html xmlns='http://www.w3.org/1999/xhtml'>\n  <body><style>\n<b/>\n</style></body>\n</html>")]
    [InlineData("a.xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><listing>\n<b/>\n</listing></body></html>", "<html xmlns='http://www.w3.org/1999/xhtml'>\n  <body><listing>\n<b/>\n</listing></body>\n</html>")]
    [InlineData("a.xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><xmp>\n<b/>\n</xmp></body></html>", "<html xmlns='http://www.w3.org/1999/xhtml'>\n  <body><xmp>\n<b/>\n</xmp></body>\n</html>")]
    [InlineData("a.xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><div style='white-space:pre'>\n<b/>\n</div></body></html>", "<html xmlns='http://www.w3.org/1999/xhtml'>\n  <body><div style='white-space:pre'>\n<b/>\n</div></body>\n</html>")]
    public void XmlDoesNotAddWhitespaceBetweenRenderedContent(string fileName, string source, string expected)
        => AssertFormats(fileName, source, expected);

    [Theory]
    [InlineData("a.xml", "<r>", "</r>")]
    [InlineData("a.js", "{\n", "}\n")]
    public void OutputBeyondTheLimitIsReportedWithoutReplacementText(string fileName, string open, string close)
    {
        var source = string.Concat(Enumerable.Repeat(open, 20_000)) + string.Concat(Enumerable.Repeat(close, 20_000));

        var result = DocumentFormattingService.Format(fileName, source, DocumentNewLines.Lf, 16, true);

        Assert.Equal(DocumentFormatOutcome.Invalid, result.Outcome);
        Assert.Contains("大きすぎる", result.Message, StringComparison.Ordinal);
        Assert.Null(result.Text);
    }

    [Theory]
    [InlineData("a.cs", "$@")]
    [InlineData("a.cs", "$")]
    [InlineData("a.js", "/[")]
    [InlineData("a.js", "}/[{}")]
    [InlineData("a.js", "<a>(")]
    [InlineData("a.js", "<a>(x):{")]
    [InlineData("a.js", "x = <a>('")]
    [InlineData("a.js", "<a")]
    [InlineData("a.js", "<a>\n(")]
    [InlineData("a.js", "x=<a/>;f(<b>(): |")]
    [InlineData("a.js", "x=<a/>;f(<b>(")]
    [InlineData("a.js", "x=<a/>;f(<b")]
    [InlineData("a.js", "x=<a/>;f(<b>(\"\\\"")]
    [InlineData("a.js", "f = <T>(a = 'x') => a; // </b> </ /* c */\n")]
    [InlineData("a.js", "f = <T>(a = '') => a; s = '</ /*';\n")]
    public void RepeatedTokensAreScannedInLinearTime(string fileName, string unit)
    {
        var source = string.Concat(Enumerable.Repeat(unit, 400_000 / unit.Length));

        var result = FormatWithTwoSpaces(fileName, source);

        Assert.NotEqual(DocumentFormatOutcome.Unsupported, result.Outcome);
    }

    [Theory]
    [InlineData("{\"a\":\"\\/\\u3042\",\"b\":1.0e+5,\"c\":\"日本語😀<>&+'\"}", "{\n  \"a\": \"\\/\\u3042\",\n  \"b\": 1.0e+5,\n  \"c\": \"日本語😀<>&+'\"\n}")]
    [InlineData("{ \"a\" : [ ] , \"b\" : { \n } , \"c\" : [ true , null ] }", "{\n  \"a\": [],\n  \"b\": {},\n  \"c\": [\n    true,\n    null\n  ]\n}")]
    [InlineData("{\"a\":\"\\ud800 , {\\\" \"}", "{\n  \"a\": \"\\ud800 , {\\\" \"\n}")]
    public void JsonKeepsTheOriginalTokens(string source, string expected)
        => AssertFormats("a.json", source, expected);

    [Theory]
    [InlineData("a.xml", "<!DOCTYPE r><r/>")]
    [InlineData("a.xml", "<r a='1' a='2'/>")]
    [InlineData("a.xml", "<r>{lone-surrogate}</r>")]
    [InlineData("a.json", "{\"a\":\"{lone-surrogate}\"}")]
    [InlineData("a.json", "[1,]")]
    [InlineData("a.json", "// c\n{}")]
    [InlineData("a.js", "x = (a) /\"/ + 1;")]
    [InlineData("a.js", "}\n/\\{/g.test(s);")]
    [InlineData("a.js", "const a = `${ ( }`;")]
    [InlineData("a.cs", "var a = $\"{(x}\";")]
    [InlineData("a.cs", "var a = \"abc")]
    [InlineData("a.cs", "#if X\nvar a = @\"x\n#endif\n{\n}\n\";")]
    [InlineData("a.cs", "#if X\n/* x\n#else\n*/\n#endif")]
    [InlineData("a.cs", "#if X\n#else\nvar a = \"\"\"\n#endif\n\"\"\";")]
    [InlineData("a.cs", "#if X\ndon't\n#endif")]
    [InlineData("a.js", "x = <p>\n{`a`}\n</q")]
    [InlineData("a.js", "x = a ? <p>src/*.js {await /'/g}</p> : 0;\nconst t = `\n   keep\n`;\n/* end */")]
    [InlineData("a.js", "x = <p><br /></q>;")]
    [InlineData("a.cs", "#if X\n/*\n#if Y\n*/\n#endif")]
    [InlineData("a.js", "const f = <T>(a = 'x') => a;\ny = <T>z</T>;")]
    [InlineData("a.js", "const f = <T>(a = 'x') => a;\na = <b>('</b> + ') => `';\nb = `\n   x\n`; // `</T>")]
    public void UnhandledInputIsReportedWithoutReplacementText(string fileName, string source)
    {
        var result = FormatWithTwoSpaces(fileName, source.Replace("{lone-surrogate}", "\ud800"));

        Assert.Equal(DocumentFormatOutcome.Invalid, result.Outcome);
        Assert.Null(result.Text);
    }

    [Theory]
    [InlineData("a.js", "{\nr = /\"/g;\ns = /'/g;\nt = /\\/*$/;\nu = /\\{/g;\nv = /[/{]/;\n}", "{\n  r = /\"/g;\n  s = /'/g;\n  t = /\\/*$/;\n  u = /\\{/g;\n  v = /[/{]/;\n}")]
    [InlineData("a.js", "{\nconst r = /`/;\nconst t = `\n  {\n`;\n}", "{\n  const r = /`/;\n  const t = `\n  {\n`;\n}")]
    [InlineData("a.js", "{\nif (x) /\\(/.test(s);\nreturn /}/;\n}", "{\n  if (x) /\\(/.test(s);\n  return /}/;\n}")]
    [InlineData("a.ts", "{\nx = a / b / c;\ny = (a) / 2 + \"/\";\nz = n! / (m) / 2; // {\nw = i++ / 2;\nv = f((t - a) / (b - a)) * (1 - f((t - c) / (d - c)));\n}", "{\n  x = a / b / c;\n  y = (a) / 2 + \"/\";\n  z = n! / (m) / 2; // {\n  w = i++ / 2;\n  v = f((t - a) / (b - a)) * (1 - f((t - c) / (d - c)));\n}")]
    [InlineData("a.js", "{\nt = `a ${ f(`b ${ { c: '}' }.c }`, \"`\") /* } */\n  + 1 } d\n  e`;\nu = 1;\n}", "{\n  t = `a ${ f(`b ${ { c: '}' }.c }`, \"`\") /* } */\n  + 1 } d\n  e`;\n  u = 1;\n}")]
    [InlineData("a.js", "{\nreturn <div {...p} /><p>{a}/{b}</p></div>;\n}", "{\n  return <div {...p} /><p>{a}/{b}</p></div>;\n}")]
    [InlineData("a.js", "{\ns = 'a\\\n  {b';\n}", "{\n  s = 'a\\\n  {b';\n}")]
    [InlineData("a.js", "{\n#x = 1;\n}", "{\n  #x = 1;\n}")]
    [InlineData("a.css", "@media print {\n#main {\ncolor:\n#fff;\n}\n}", "@media print {\n  #main {\n    color:\n    #fff;\n  }\n}")]
    [InlineData("a.cs", "{\nvar a = $\"{(x ? \"{\" : \"\")}\";\nvar b = $@\"{Get(\"a\")}\";\nvar c = @$\"{{{d:yyyy\"\"}\n  {Get('}')} \"\"\";\nvar e = $\"{global::A.B,3:#'}\";\n}", "{\n  var a = $\"{(x ? \"{\" : \"\")}\";\n  var b = $@\"{Get(\"a\")}\";\n  var c = @$\"{{{d:yyyy\"\"}\n  {Get('}')} \"\"\";\n  var e = $\"{global::A.B,3:#'}\";\n}")]
    [InlineData("a.cs", "{\nvar a = $\"\"\"\n  {Get(\"\"\"\n }\n \"\"\")} (\n  \"\"\";\nvar b = $$\"\"\"{ {{x switch {\n  _ => \"}\" }}} }\"\"\";\nvar c = 1;\n}", "{\n  var a = $\"\"\"\n  {Get(\"\"\"\n }\n \"\"\")} (\n  \"\"\";\n  var b = $$\"\"\"{ {{x switch {\n  _ => \"}\" }}} }\"\"\";\n  var c = 1;\n}")]
    [InlineData("a.cs", "{\n  #region Don't {\n  #pragma warning disable // '\n  #error \"\n  #warning (\nint a;\n  #endregion Don't\n}", "{\n#region Don't {\n#pragma warning disable // '\n#error \"\n#warning (\n  int a;\n#endregion Don't\n}")]
    [InlineData("a.js", "{\nexport default /}/;\nfor (const x of /{/.source) {}\nfor await (const y of /(/.source) {}\nz = a.default / (b) / 2;\n}", "{\n  export default /}/;\n  for (const x of /{/.source) {}\n  for await (const y of /(/.source) {}\n  z = a.default / (b) / 2;\n}")]
    [InlineData("a.js", "{\nv = (\n<>\n<p a=\"{\" b={f({\nc: 1 })}>it's `x` // {`\n  {`}\n</p>\n<br />\n</>\n);\nw = `\n  {`;\nn = a <<b;\n}", "{\n  v = (\n    <>\n    <p a=\"{\" b={f({\n        c: 1 })}>it's `x` // {`\n  {`}\n    </p>\n    <br />\n    </>\n  );\n  w = `\n  {`;\n  n = a <<b;\n}")]
    [InlineData("a.js", "{\nconst f = <T>(x) => x;\n}", "{\n  const f = <T>(x) => x;\n}")]
    [InlineData("a.js", "{\ntype F = <T>(x: T) => T;\n}", "{\n  type F = <T>(x: T) => T;\n}")]
    [InlineData("a.js", "{\nconst f = <T: Object>(x: T): T => x;\n}", "{\n  const f = <T: Object>(x: T): T => x;\n}")]
    [InlineData("a.js", "{\nconst f = <T, U = string>(\nx: T,\ny: Array<U>,\n) => {\n};\n}", "{\n  const f = <T, U = string>(\n    x: T,\n    y: Array<U>,\n  ) => {\n  };\n}")]
    [InlineData("a.js", "type O = {\n<T>(x: T): T;\n};", "type O = {\n  <T>(x: T): T;\n};")]
    [InlineData("a.js", "{\nv = <A<string> b={1}>\n{c}\n</A>;\n}", "{\n  v = <A<string> b={1}>\n  {c}\n  </A>;\n}")]
    [InlineData("a.js", "{\nv = <b>(x)</b>;\nw = <b>(a): {x => y}</b>;\nu = <T>(x) => x;\n}", "{\n  v = <b>(x)</b>;\n  w = <b>(a): {x => y}</b>;\n  u = <T>(x) => x;\n}")]
    [InlineData("a.js", "{\nx = <a />;\nconst o = of<Person>({ name: 'Tim' });\nf?.<T>(e);\no.m?.<T>(e);\n}", "{\n  x = <a />;\n  const o = of<Person>({ name: 'Tim' });\n  f?.<T>(e);\n  o.m?.<T>(e);\n}")]
    [InlineData("a.js", "x = <a />;\nclass A {\nstatic of<T>(x: T) {\n}\ndelete<T>(url: string) {\n}\nthrow<T>(e: T): void {\n}\n}", "x = <a />;\nclass A {\n  static of<T>(x: T) {\n  }\n  delete<T>(url: string) {\n  }\n  throw<T>(e: T): void {\n  }\n}")]
    [InlineData("a.js", "x = <a />;\nclass A {\nstatic clone: <T /*extends Message*/>(msg: T) => T;\n}\nconst f = <T /* a */>(x: T) => x;", "x = <a />;\nclass A {\n  static clone: <T /*extends Message*/>(msg: T) => T;\n}\nconst f = <T /* a */>(x: T) => x;")]
    [InlineData("a.js", "x = <a />;\nconst f = <T>(\n// 1) first\nx: T,\n) => x;", "x = <a />;\nconst f = <T>(\n  // 1) first\n  x: T,\n) => x;")]
    [InlineData("a.js", "{\nconst a = <li>(optional): don't use <Code v={'x'} /></li>;\nb = <i>(a): see {b}\nit's</i>;\n}", "{\n  const a = <li>(optional): don't use <Code v={'x'} /></li>;\n  b = <i>(a): see {b}\n  it's</i>;\n}")]
    [InlineData("a.js", "x = `${<li>(a): x, y's</li>}\n  y`;", "x = `${<li>(a): x, y's</li>}\n  y`;")]
    [InlineData("a.js", "{\nf(a, <li>(a): x, y's</li>);\nv = [x, <li>(a): b\nc's</li>];\n}", "{\n  f(a, <li>(a): x, y's</li>);\n  v = [x, <li>(a): b\n    c's</li>];\n}")]
    [InlineData("a.js", "const a = <code>src/*.js</code>;\nconst t = `\n   keep\n`;\n/* end */", "const a = <code>src/*.js</code>;\nconst t = `\n   keep\n`;\n/* end */")]
    [InlineData("a.js", "const q = /\"/g;\nconst a = <code>src/*.js</code>;\nconst b = <br />;\nconst t = `\n   keep\n`;\n/* end */", "const q = /\"/g;\nconst a = <code>src/*.js</code>;\nconst b = <br />;\nconst t = `\n   keep\n`;\n/* end */")]
    [InlineData("a.js", "const l = [<a href=\"https://a.b\">https://a.b</a>, `\n   see https://c.d`, 1\n];", "const l = [<a href=\"https://a.b\">https://a.b</a>, `\n   see https://c.d`, 1\n];")]
    [InlineData("a.js", "const Badge = <T>({icon = <Icon>x</Icon>, item}: Props<T>) => {\nreturn <b>{icon}</b>;\n};", "const Badge = <T>({icon = <Icon>x</Icon>, item}: Props<T>) => {\n  return <b>{icon}</b>;\n};")]
    [InlineData("a.js", "const f = <T>({re = /\\//, x}: P<T>) => {\nreturn <b />;\n};", "const f = <T>({re = /\\//, x}: P<T>) => {\n  return <b />;\n};")]
    [InlineData("a.js", "x = <B<<T>(x: T) => T> />;\n{\ny;\n}", "x = <B<<T>(x: T) => T> />;\n{\n  y;\n}")]
    [InlineData("a.js", "x = <a\n.b>src/*.js</a.b>;\nconst t = `\n   keep\n`;\n/* end */", "x = <a\n.b>src/*.js</a.b>;\nconst t = `\n   keep\n`;\n/* end */")]
    [InlineData("a.js", "s = '</p>';\n// <br />\nr = /<\\/a>/g;\nconst f = <T>(x: T): T => x;\ntype O = {\n<T>(x: T): T,\n};", "s = '</p>';\n// <br />\nr = /<\\/a>/g;\nconst f = <T>(x: T): T => x;\ntype O = {\n  <T>(x: T): T,\n};")]
    [InlineData("a.cs", "#if DEBUG\n/*\n#if X\na\n#else\nb\n#endif\n*/\nclass A\n{\n}\n#endif", "#if DEBUG\n/*\n#if X\na\n#else\nb\n#endif\n*/\nclass A\n{\n}\n#endif")]
    [InlineData("a.js", "const route = <code>/*</code>;\nconst css = `\n    keep\n`;\nconst onClick = /** @param {Event} e */ (e) => e;", "const route = <code>/*</code>;\nconst css = `\n    keep\n`;\nconst onClick = /** @param {Event} e */ (e) => e;")]
    [InlineData("a.js", "const rows = [\n  { path: <code className=\"p\">/*</code>, sql: `\n      SELECT\n  `, sort: /** @type {Cmp} */ (a, b) => a - b },\n];", "const rows = [\n  { path: <code className=\"p\">/*</code>, sql: `\n      SELECT\n  `, sort: /** @type {Cmp} */ (a, b) => a - b },\n];")]
    [InlineData("a.js", "const a = <code>(x): /*</code>;\nconst t = `\n    keep\n`;\nconst f = async /* c */ (a) => a;", "const a = <code>(x): /*</code>;\nconst t = `\n    keep\n`;\nconst f = async /* c */ (a) => a;")]
    [InlineData("a.js", "const a = <code>(a, /*</code>;\nconst t = `\n    keep\n`;\nconst f = (/* c */ b) => b;", "const a = <code>(a, /*</code>;\nconst t = `\n    keep\n`;\nconst f = (/* c */ b) => b;")]
    [InlineData("a.js", "function f() {\nreturn<p>()://</p>, `\n   keep\n`;\n}", "function f() {\n  return<p>()://</p>, `\n   keep\n`;\n}")]
    [InlineData("a.js", "{\nconst ที่ = 4;\na = ที่ / 2; // it's 1/2\nb = 𠮷 / 2; // it's 1/2\nc = e\u0301 / 2; // it's 1/2\n}", "{\n  const ที่ = 4;\n  a = ที่ / 2; // it's 1/2\n  b = 𠮷 / 2; // it's 1/2\n  c = e\u0301 / 2; // it's 1/2\n}")]
    [InlineData("a.js", "{\nconst a = b\n!/'/.test(a) && foo()\n}", "{\n  const a = b\n  !/'/.test(a) && foo()\n}")]
    [InlineData("a.ts", "{\nconst a = b\n!/'/.test(a) && foo()\nc = d! / 2; // it's 1/2\n}", "{\n  const a = b\n  !/'/.test(a) && foo()\n  c = d! / 2; // it's 1/2\n}")]
    public void CodeLiteralsAreSkippedAndKept(string fileName, string source, string expected)
        => AssertFormats(fileName, source, expected);

    [Theory]
    [InlineData("a = <b>('</b> + ') => `';")]
    [InlineData("a = <b>(\"</b> + \") => `\";")]
    [InlineData("a = <code>(`</code>;\nc = `) => x`;")]
    [InlineData("a = <b>(/[</b> + ']/) => `';")]
    [InlineData("a = <b>(x): '</b> + ' => `';")]
    [InlineData("a = <>('</> + ') => `';")]
    [InlineData("a = <b>('{') => `'}</b>;")]
    [InlineData("a = <b c='\\'></b> + '>(x) => `';")]
    [InlineData("a = <b c='\\'/> + '>(x) => `';")]
    [InlineData("const f = <T>(a: T) => a;\na = <b>('</b> + ') => `';")]
    [InlineData("x = a / <b>`</b>;")]
    [InlineData("x = (a) / <b>`</b>;")]
    [InlineData("const f = <T>(a = 'x') => a;\na = <b>('</b> + ') => `';")]
    [InlineData("const f = <T>(a = '{') => a;\na = <b>('</b> + ') => `';")]
    [InlineData("const f = <T>(a = '</b>') => a;\na = <b>('</b> + ') => `';")]
    [InlineData("a = <b>('</b> + ') => `';\nconst f = <T>(a = 'x') => a;")]
    [InlineData("a = <b>('</b> + ') => `';\nc = <i>('</i> + ') => 1';")]
    [InlineData("a = <b>('</ /* c */ b> + ') => `';")]
    [InlineData("a = < /* c */ b>('</b> + ') => `';")]
    [InlineData("a = < b>('</b> + ') => `';")]
    [InlineData("a = <\n// c\nb>('< / b> + ') => `';")]
    [InlineData("a = < >('< / > + ') => `';")]
    public void TemplateTextAfterAmbiguousMarkupIsNeverChanged(string head)
    {
        var source = head + "\nb = `\n   x\n`; // `";

        var result = FormatWithTwoSpaces("a.js", source);

        Assert.True(result.Outcome == DocumentFormatOutcome.Invalid || result.Text == source, result.Text);
    }

    [Theory]
    [InlineData("x = <a />;\nconst f = <T>(a = '{') => a;")]
    [InlineData("const f = <T>(a = '</b>') => a;")]
    [InlineData("const f = <T>(a = '</b>') => a;\nconst g = <T>(a = `/>`, b = /x/) => a;")]
    [InlineData("x = a / <b>y</b>;\nz = a / /'/.source.length;\nw = a / b / c; // </x>")]
    [InlineData("const f = <T>(a = 'x') => a;\ny = <br />;")]
    [InlineData("const f = <T>(a = 'x') => a;\ny = <b>z</b>;")]
    [InlineData("const f = <T>(a = '</b>') => a;\ny = <Tree>z</Tree>;")]
    [InlineData("const f = <T, U = string>(x: T = ')') => x;\ny = <br />;")]
    [InlineData("const f = <T: Object>(x: T = ')') => x;\ny = <br />;")]
    [InlineData("x = < b>it's // `</ b >;\ny = < >it's< / >;\nz = < /* c */ p\n>don't</ /* c */ p\n// c\n>;")]
    [InlineData("x = <br / >;\ny = <br /\n/* c */ >;\nz = <a . b c='x'>it's</a\n.\nb>;")]
    [InlineData("x = <a /* c */ : b d = <i/>>it's</a:b>;\ny = <B < string > e=\n<i/> />;\nz = 'x';")]
    [InlineData("v = a < b;\nw = a <b> (c);\nx = x\n< y;\ny = f< T >(x);\nz = a << b >> c <= d;\nu = (a) < b > c[0] < d;\ni++ < n; // </x>")]
    [InlineData("const f = <T: {a: string}>(a: T, b: string = 'x'): T => a;\nx = <b />;")]
    [InlineData("const f = <T: Array<string>>(a: T, b = 'x'): T => a;\nx = <b />;")]
    [InlineData("const f = <T: Foo | Bar>(a: T, b = 'x') => a;\nx = <b />;")]
    [InlineData("const f = <T: ?Foo>(a: T, b = 'x') => a;\nx = <b />;")]
    [InlineData("const f = <T: 'a' | 'b'>(a: T, b = 'x') => a;\nx = <b />;")]
    [InlineData("const f = <T: (x: string) => void>(a: T, b = 'x') => a;\nx = <b />;")]
    [InlineData("const f = <T: /* c */ [string]>(a: T, b = 'x') => a;\nx = <b />;")]
    [InlineData("const f = <T: {a: string} = {a: string}>(a: T, b = 'x') => a;\nx = <b />;")]
    [InlineData("const f = <T: Foo<U>, U: Foo>(a: T, b = 'x') => a;\nx = <b />;")]
    [InlineData("const f = <T: {a: string}>(a = '</T>') => a;")]
    [InlineData("const f = <T>(a = `${b ? `)` : 1}`) => a;")]
    [InlineData("const f = <T>(a = `${'`' + /`/.source + {c: `${d}`}.c /* ` */}`) => a;\nx = <b />;")]
    [InlineData("x = a</`/;\nb = `\n   x\n`;")]
    [InlineData("x = a</ re/.source;\nb = `\n   x\n`;")]
    public void LiteralsInTypeParametersAndMarkupAfterDivisionAreKept(string source)
        => AssertFormats("a.js", source, source);

    [Fact]
    public void ManyCallPropertiesWithoutArrowsAreFormatted()
    {
        var members = string.Concat(Enumerable.Range(0, 2_000).Select(index => $"<T{index}>(x: T{index}, name: string): T{index},\n"));
        var source = "x = <a />;\ntype O = {\n" + members + "};";

        var result = FormatWithTwoSpaces("a.js", source);

        Assert.Equal(DocumentFormatOutcome.Success, result.Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"a\":")]
    [InlineData("not json")]
    public void InvalidJsonDoesNotReturnReplacementText(string source)
    {
        var result = DocumentFormattingService.Format(@"C:\tmp\a.json", source, DocumentNewLines.Lf,
            indentationSize: 2, convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Invalid, result.Outcome);
        Assert.Null(result.Text);
    }

    [Fact]
    public void BraceLanguageUsesTabsWhenSpacesAreNotRequested()
    {
        var result = DocumentFormattingService.Format(@"C:\tmp\Sample.cs", "class A\n{\nint b;\n}",
            DocumentNewLines.Lf, indentationSize: 4, convertTabsToSpaces: false);

        Assert.Equal("class A\n{\n\tint b;\n}", result.Text);
    }

    [Fact]
    public void InvalidSyntaxDoesNotReturnReplacementText()
    {
        var result = DocumentFormattingService.Format(
            @"C:\tmp\Sample.cs",
            "class Sample\n{",
            DocumentNewLines.Lf,
            indentationSize: 4,
            convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Invalid, result.Outcome);
        Assert.Null(result.Text);
    }

    [Fact]
    public void IndentationSensitiveFormatsAreNotChanged()
    {
        var result = DocumentFormattingService.Format(
            @"C:\tmp\settings.yml",
            "root:\n  child: value",
            DocumentNewLines.Lf,
            indentationSize: 4,
            convertTabsToSpaces: true);

        Assert.Equal(DocumentFormatOutcome.Unsupported, result.Outcome);
        Assert.Null(result.Text);
    }
}
