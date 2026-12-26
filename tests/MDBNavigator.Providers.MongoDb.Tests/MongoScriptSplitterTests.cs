namespace MDBNavigator.Providers.MongoDb.Tests
{
    // Where the statements of a script are. "|" in the expected texts stands between two of them.
    public class MongoScriptSplitterTests
    {
        private static string[] Texts(string script) => [.. MongoScriptSplitter.Split(script).Select(place => script[place.Start..place.End])];

        [Theory]
        [InlineData("db.a.find()", "db.a.find()")]
        [InlineData("db.a.find();", "db.a.find()")]
        [InlineData(";;db.a.find();;", "db.a.find()")]
        [InlineData("a;b", "a|b")]
        [InlineData("a ; b ;", "a|b")]
        [InlineData("a\nb", "a|b")]
        [InlineData("a\r\nb", "a|b")]
        [InlineData("a\rb", "a|b")]
        [InlineData("a\n\n\nb\n", "a|b")]
        // On one line without a ;: one statement, which its reader refuses with the place.
        [InlineData("a() b()", "a() b()")]
        [InlineData("", "")]
        [InlineData(" \r\n\t ", "")]
        [InlineData(";", "")]
        // A ; or a line end inside brackets, texts, regular expressions and templates.
        [InlineData("f({\n a: 1,\n b: 2\n})\ng()", "f({\n a: 1,\n b: 2\n})|g()")]
        [InlineData("f([1;2]);g", "f([1;2])|g")]
        [InlineData("f(';');g", "f(';')|g")]
        [InlineData("f(\"a\\\";b\");g", "f(\"a\\\";b\")|g")]
        [InlineData("f('it\\'s;');g", "f('it\\'s;')|g")]
        [InlineData("f(/;/);g", "f(/;/)|g")]
        [InlineData("f(/[/;]/);g", "f(/[/;]/)|g")]
        [InlineData("f(/\\/;/i);g", "f(/\\/;/i)|g")]
        [InlineData("`a;\nb`;g", "`a;\nb`|g")]
        [InlineData("`a\\`;`;g", "`a\\`;`|g")]
        [InlineData("'a\\\nb';g", "'a\\\nb'|g")]
        [InlineData("'a\\\r\nb';g", "'a\\\r\nb'|g")]
        // A chain goes over the line ends.
        [InlineData("db.a.find()\n.limit(1)", "db.a.find()\n.limit(1)")]
        [InlineData("db.a.find()\n\n  .limit(1)\nb", "db.a.find()\n\n  .limit(1)|b")]
        [InlineData("db.a.find()\n// c\n/* d */\n.limit(1)", "db.a.find()\n// c\n/* d */\n.limit(1)")]
        [InlineData("db.\na.find\n({})\nb", "db.\na.find\n({})|b")]
        [InlineData("db\n[\"a\"].find()", "db\n[\"a\"].find()")]
        // A ; ends it all the same.
        [InlineData("db.a.find();\n.limit(1)", "db.a.find()|.limit(1)")]
        // Comments around a statement don't belong to it.
        [InlineData("// a; b\ndb.a.find() // c; d\n/* e;\nf */ g()", "db.a.find()|g()")]
        [InlineData("/* a */ db.a.find() /* b */", "db.a.find()")]
        [InlineData("a /* one\ntwo */ b", "a|b")]
        [InlineData("a /* one two */ b", "a /* one two */ b")]
        [InlineData("a\n// the end", "a")]
        [InlineData("f('// no comment');g('/* nor this */')", "f('// no comment')|g('/* nor this */')")]
        // What has no end.
        [InlineData("a\n/* b\nc", "a|/* b\nc")]
        [InlineData("f('a\nb", "f('a\nb")]
        [InlineData("'a\nb", "'a|b")]
        [InlineData("/a\nb", "/a|b")]
        [InlineData("f(\na;\nb", "f(\na;\nb")]
        // A closing bracket too many doesn't swallow what comes after it.
        [InlineData("a))\nb;c", "a))|b|c")]
        [InlineData(")\n(a\nb)", ")\n(a\nb)")]
        public void A_script_is_cut_into_its_statements(string script, string expected)
            => Assert.Equal(expected.Length == 0 ? [] : expected.Split('|'), Texts(script));

        [Fact]
        public void The_line_ends_and_blanks_of_Unicode_count_too()
        {
            var (noBreak, byteOrderMark, lineSeparator, ideographic) = ((char)0xA0, (char)0xFEFF, (char)0x2028, (char)0x3000);

            Assert.Equal(["a", "b"], Texts($"{byteOrderMark}a{noBreak}{lineSeparator}{ideographic}b"));
        }

        [Theory]
        [InlineData("a\nb\nc", new[] { 1, 2, 3 })]
        [InlineData("a\r\nb\r\n\r\nc", new[] { 1, 2, 4 })]
        [InlineData("a\rb\r\rc", new[] { 1, 2, 4 })]
        [InlineData("a;b\n;c", new[] { 1, 1, 2 })]
        [InlineData("// one\n/* two\nthree */ a", new[] { 3 })]
        [InlineData("f(\n\n);\ng", new[] { 1, 4 })]
        public void A_statement_knows_its_line(string script, int[] lines)
            => Assert.Equal(lines, MongoScriptSplitter.Split(script).Select(place => place.Line));
    }
}
