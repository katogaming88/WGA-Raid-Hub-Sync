using System.Text.Json.Nodes;

namespace Sync.Tests;

public sealed class LuaTableTests
{
    private static JsonNode? Db(string lua) => LuaTable.Parse(lua)["RCPL_DB"];

    [Fact]
    public void ReadsTheShapeTheGameWrites()
    {
        var db = Db("""
            RCPL_DB = {
            ["characters"] = {
            ["Kato-Stormrage"] = {
            ["sparks"] = {
            ["seenAt"] = 1796222628,
            ["checkedAt"] = 1796222630,
            ["data"] = 3,
            },
            ["crests"] = {
            ["data"] = {
            {
            ["track"] = "Myth",
            ["quantity"] = 12,
            }, -- [1]
            {
            ["track"] = "Hero",
            ["quantity"] = 0,
            }, -- [2]
            },
            },
            },
            },
            ["debug"] = false,
            ["ratio"] = 0.25,
            ["big"] = 1e+15,
            ["neg"] = -7,
            }
            """)!;
        Assert.Equal(3, (long)db["characters"]!["Kato-Stormrage"]!["sparks"]!["data"]!);
        var crests = db["characters"]!["Kato-Stormrage"]!["crests"]!["data"]!.AsArray();
        Assert.Equal(["Myth", "Hero"], crests.Select(c => (string)c!["track"]!));
        Assert.False((bool)db["debug"]!);
        Assert.Equal(0.25, (double)db["ratio"]!);
        Assert.Equal(1e15, (double)db["big"]!);
        Assert.Equal(-7, (long)db["neg"]!);
    }

    [Fact]
    public void ReadsStringsAsTheGameWritesThem()
    {
        var db = Db("""
            RCPL_DB = {
            ["link"] = "\124cffa335ee\124Hitem:123\124h[Cloak]\124h\124r",
            ["quote"] = "say \"hi\" \\ now",
            ["lines"] = "a\nb",
            ["raw"] = "Katorrí-Stormrage",
            ["escaped"] = "Katorr\195\173",
            }
            """)!;
        Assert.Equal("|cffa335ee|Hitem:123|h[Cloak]|h|r", (string)db["link"]!);
        Assert.Equal("say \"hi\" \\ now", (string)db["quote"]!);
        Assert.Equal("a\nb", (string)db["lines"]!);
        Assert.Equal("Katorrí-Stormrage", (string)db["raw"]!);
        Assert.Equal("Katorrí", (string)db["escaped"]!);
    }

    [Fact]
    public void KeysOneToNMakeAnArrayAndAnythingElseAnObject()
    {
        var db = Db("RCPL_DB = { a = { 10, 20, 30 }, b = { [2] = \"y\", [1] = \"x\" }, c = { [1] = 1, [3] = 3 }, d = {}, e = { 1, 2, name = \"x\" } }")!;
        Assert.Equal([10L, 20L, 30L], db["a"]!.AsArray().Select(v => (long)v!));
        Assert.Equal(["x", "y"], db["b"]!.AsArray().Select(v => (string)v!)); // written out of order, still 1..n
        Assert.Equal(["1", "3"], db["c"]!.AsObject().Select(p => p.Key));
        Assert.IsType<JsonObject>(db["d"]);
        Assert.Equal(["1", "2", "name"], db["e"]!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public void ANilValueIsNotThereAndALaterKeyWins()
    {
        var db = Db("RCPL_DB = { gone = nil, kept = 1, kept = 2, [\"x\"] = 5, [\"x\"] = nil }")!;
        Assert.Equal(["kept"], db.AsObject().Select(p => p.Key));
        Assert.Equal(2, (long)db["kept"]!);
    }

    [Fact]
    public void ReadsSeveralAssignmentsAndComments()
    {
        var vars = LuaTable.Parse("""
            -- a comment
            A = 1
            --[[ a block
            comment ]]
            B = { "x" } -- trailing
            C = nil
            """);
        Assert.Equal(1, (long)vars["A"]!);
        Assert.Equal("x", (string)vars["B"]![0]!);
        Assert.Null(vars["C"]);
    }

    [Theory]
    [InlineData("RCPL_DB = {")]
    [InlineData("RCPL_DB = { [\"a\"] = \"unclosed }")]
    [InlineData("RCPL_DB = { [\"a\"] = }")]
    [InlineData("RCPL_DB = oops")]
    [InlineData("RCPL_DB = { [\"a\"] 1 }")]
    [InlineData("= 5")]
    [InlineData("RCPL_DB = 12abc")]
    [InlineData("RCPL_DB = \"a\\999\"")]
    [InlineData("RCPL_DB = { f() }")]
    public void RefusesWhatIsNotSavedVariablesText(string lua) =>
        Assert.Throws<LuaParseException>(() => LuaTable.Parse(lua));

    [Fact]
    public void RefusesTablesNestedFarTooDeeply()
    {
        var deep = "RCPL_DB = " + string.Concat(Enumerable.Repeat("{", 200)) + string.Concat(Enumerable.Repeat("}", 200));
        Assert.Throws<LuaParseException>(() => LuaTable.Parse(deep));
    }

    [Fact]
    public void SaysWhichLineWentWrong()
    {
        var e = Assert.Throws<LuaParseException>(() => LuaTable.Parse("A = 1\nB = 2\nC = ???\n"));
        Assert.Contains("line 3", e.Message);
    }
}
