using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Element.Science.Catalog;
using Element.Science.Http;
using Microsoft.AspNetCore.Http;

namespace Element.Science.Tests;

/// <summary>The parts of the v2 engine whose arithmetic or text rules are worth checking on small, made-up input.</summary>
public class CatalogEngineTests
{
    private static readonly NumericProperty Size = new("size", "sizes.main");

    private static JsonObject Record(int number, string size) => new()
    {
        ["atomic_number"] = number,
        ["symbol"] = "E" + number,
        ["sizes"] = new JsonObject { ["main"] = JsonNode.Parse(size) },
    };

    [Fact]
    public void StatisticsIgnoreMissingValuesAndUseThePopulationDeviation()
    {
        var statistics = PropertyStatistics.Of([2, null, 4, 4, 4, 5, 5, 7, 9, null]);

        Assert.Equal(new PropertyStatistics(Count: 8, Missing: 2, Min: 2, Max: 9, Mean: 5, Median: 4.5, StandardDeviation: 2), statistics);
    }

    [Fact]
    public void StatisticsOfOneValueAndOfNone()
    {
        Assert.Equal(new PropertyStatistics(1, 0, 7.5, 7.5, 7.5, 7.5, 0), PropertyStatistics.Of([7.5]));
        Assert.Equal(new PropertyStatistics(0, 1, null, null, null, null, null), PropertyStatistics.Of([null]));
    }

    [Fact]
    public void StatisticsShowNoBinaryNoise()
    {
        // 0.1 + 0.2 is 0.30000000000000004 as a double.
        Assert.Equal(0.15, PropertyStatistics.Of([0.1, 0.2]).Mean);
        Assert.Equal(0.2, PropertyStatistics.Of([0.1, 0.2, 0.3]).Mean);
    }

    [Fact]
    public void EqualValuesShareARankAndTheNextRankIsSkipped()
    {
        JsonObject[] records = [Record(1, "5"), Record(2, "9.5"), Record(3, "null"), Record(4, "9.50"), Record(5, "1")];

        var report = PropertyReport.Of(records, Size, groupBy: null);

        Assert.Equal([3, 1, null, 1, 4], report.Values.Select(value => value.Rank));
        Assert.Equal("9.50", report.Values[3].Value!.ToJsonString()); // as the snapshot spells it
    }

    [Fact]
    public void OnATieTheLowerAtomicNumberNamesBothEnds()
    {
        JsonObject[] records = [Record(1, "2"), Record(2, "9"), Record(3, "1"), Record(4, "9"), Record(5, "1")];

        var summary = PropertyReport.Summarize(records, Size);

        Assert.Equal("E2", summary.Max.Symbol);
        Assert.Equal("E3", summary.Min.Symbol);
    }

    [Fact]
    public void APropertyOfAListIsItsFirstItem()
    {
        Assert.Equal(762.466, Size.Value(Record(1, "[762.466, 1561.876]")));
        Assert.Null(Size.Value(Record(1, "[]")));
        Assert.Null(Size.Value(JsonNode.Parse("""{"sizes":null}""")!.AsObject()));
    }

    [Theory]
    [InlineData("null", false)]
    [InlineData("\"\"", false)]
    [InlineData("[]", false)]
    [InlineData("{}", false)]
    [InlineData("""{"a":null,"b":[],"c":{"d":""}}""", false)]
    [InlineData("0", true)]
    [InlineData("false", true)]
    [InlineData("""{"a":null,"b":[null,{"c":"x"}]}""", true)]
    public void DataIsAtLeastOneScalarSomewhereInside(string json, bool hasData)
    {
        Assert.Equal(hasData, RecordPath.HasData(JsonNode.Parse(json)));
    }

    [Theory]
    [InlineData(10.0, null, "2,4")]
    [InlineData(null, 9.99, "1")]
    [InlineData(9.99, 10.0, "1,2")]
    [InlineData(null, null, "1,2,4")] // open on both sides still means "has a value"
    public void ARangeIncludesItsLimitsAndNeverAMissingValue(double? min, double? max, string expected)
    {
        JsonObject[] records = [Record(1, "9.99"), Record(2, "10"), Record(3, "null"), Record(4, "1e3")];
        var range = new PropertyRange(Size, min, max);

        Assert.Equal(expected, string.Join(',', records.Where(range.Includes).Select(record => record["atomic_number"])));
    }

    [Theory]
    [InlineData(2.0, 1.0)]
    [InlineData(double.NaN, null)]
    [InlineData(null, double.PositiveInfinity)]
    public void AnImpossibleRangeCannotBeCreated(double? min, double? max)
    {
        Assert.Throws<InvalidQueryException>(() => new PropertyRange(Size, min, max));
    }

    [Fact]
    public void APageKnowsItsPlaceAmongTheMatches()
    {
        JsonObject[] matches = [Record(1, "1"), Record(2, "1"), Record(3, "1"), Record(4, "1"), Record(5, "1")];
        (int Rows, int Pages, int? Previous, int? Next) Cut(int number, int size)
        {
            var page = new PageRequest(number, size).Of(matches);
            return (page.Rows.Count, page.Pages, page.Previous, page.Next);
        }

        Assert.Equal((2, 3, null, 2), Cut(1, 2));
        Assert.Equal((1, 3, 2, null), Cut(3, 2));
        Assert.Equal((5, 1, null, null), Cut(1, 5));
        Assert.Equal((0, 3, 3, null), Cut(4, 2));
        Assert.Equal((0, 3, null, null), Cut(int.MaxValue, 2)); // page * size would overflow
        Assert.Equal(1, new PageRequest(1, 30).Of([]).Pages);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(1, 0)]
    [InlineData(1, 251)]
    public void APageOutsideTheLimitsCannotBeCreated(int number, int size)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PageRequest(number, size));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890")] // 121
    public void ASearchPhraseNeedsSomeTextButNotTooMuch(string text)
    {
        Assert.Throws<InvalidQueryException>(() => new SearchPhrase(text));
    }

    [Theory]
    [InlineData("demir(iii) oksit", true, true)]
    [InlineData("iyi demir", false, true)]
    [InlineData("(demir)", false, true)]
    [InlineData("xdemir ydemir", false, false)]
    [InlineData("xdemir demir", false, true)] // the first hit is inside a word, the second begins one
    public void APhraseBeginsATextOrAWordInIt(string text, bool begins, bool beginsAWord)
    {
        var phrase = new SearchPhrase(" DEMİR ");

        Assert.Equal(begins, phrase.Begins(text));
        Assert.Equal(beginsAWord, phrase.BeginsAWordOf(text));
        Assert.True(phrase.IsIn(text));
    }

    [Theory]
    [InlineData("demir oksit", "demir(iii) oksit", true, false)] // both words, not next to each other
    [InlineData(" Oksit\u00a0 DEMİR", "demir(iii) oksit", true, false)] // any order, any kind of blank
    [InlineData("demir  oksit", "demir oksit", true, true)] // two blanks are one
    [InlineData("demir tuz", "demir oksit", false, false)]
    [InlineData("¨", "a b", false, false)] // folds to a blank, which is no word
    public void EveryWordOfAPhraseMustBeInTheText(string phrase, string text, bool matches, bool isWhole)
    {
        Assert.Equal(matches, new SearchPhrase(phrase).Matches(text));
        Assert.Equal(isWhole, new SearchPhrase(phrase).IsIn(text));
    }

    [Fact]
    public void APhraseThatIsNotUnicodeTextCannotBeCreated()
    {
        // Built here because an attribute stores its text as UTF-8, which has no half surrogate pairs.
        foreach (var text in new[] { "\ufffe", "fe " + (char)0xD800, (char)0xDC00 + "fe" })
            Assert.Contains("q ", Assert.Throws<InvalidQueryException>(() => new SearchPhrase(text)).Message);
    }

    [Theory]
    [InlineData("names,names.tr", """{"names":{"tr":"Demir","en":"Iron"}}""")]
    [InlineData("names.tr,names", """{"names":{"tr":"Demir","en":"Iron"}}""")]
    [InlineData("a.b.c,names.en,a.x,names.tr", """{"names":{"en":"Iron","tr":"Demir"},"a":{"x":[1.50,null],"b":{"c":"ı>&"}}}""")]
    [InlineData("none,none.at,a", """{"none":null,"a":{"b":{"c":"ı>&"},"x":[1.50,null]}}""")]
    [InlineData("none.at.all", """{"none":{"at":{"all":null}}}""")] // the nesting stays when the parent has no value
    public void AProjectionShowsEachPathOnceInItsPlace(string paths, string expected)
    {
        JsonObject[] records =
        [
            JsonNode.Parse("""{"names":{"tr":"Demir","en":"Iron"},"a":{"b":{"c":"ı>&"},"x":[1.50,null]},"none":null}""")!.AsObject(),
            JsonNode.Parse("""{"names":null,"a":null,"none":{"at":{"all":1}}}""")!.AsObject(),
        ];
        var projection = new Projection(new ScientificCatalog(records, CatalogKind.Elements), paths.Split(','));

        Assert.Equal(expected, Snapshots.Body(Utf8Answer.Json(writer => projection.Write(writer, records[0]))));
    }

    [Fact]
    public void AFullListCostsLessMemoryThanItsOwnSize()
    {
        // A hundred of these at once ran a 512 MB container out of memory when every request copied the records and the text.
        var context = new DefaultHttpContext { Request = { QueryString = new QueryString("?view=full&pageSize=250") } };
        var size = Snapshots.Body(Snapshots.Elements.List(context.Request)).Length;

        // Without room for it the answer is built and then given up, which returns its blocks to the pool.
        long Build()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Snapshots.Send(Assert.IsType<Utf8Answer>(Snapshots.Elements.List(context.Request)), Stream.Null, new ServiceCapacity { AnswerBytes = 0 });
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // The smallest of several: the first run fills the pool, and tests that run at the same time can empty it again.
        var allocated = Enumerable.Range(0, 10).Min(_ => Build());

        Assert.True(allocated < size, $"{allocated} bytes allocated for an answer of {size}");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(64 * 1024, 3)]
    [InlineData(100_000, 7)] // pieces that do not fit the blocks
    public void AnAnswerSendsExactlyWhatWasWritten(int pieceLength, int pieces)
    {
        var expected = string.Concat(Enumerable.Range(0, pieces).Select(piece => new string((char)('a' + piece), pieceLength)));
        Utf8Answer Write() => new("text/plain", target =>
        {
            for (var piece = 0; piece < pieces; piece++)
                target.Write(Encoding.UTF8.GetBytes(expected, piece * pieceLength, pieceLength));
        });

        Assert.Equal(expected, Snapshots.Body(Write()));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(expected)))[..24], Snapshots.Send(Write(), Stream.Null, new ServiceCapacity()).Headers.ETag.ToString()[3..^1]);
    }

    [Theory]
    [InlineData(0.30000000000000004, 0.3)]
    [InlineData(6.02214076e23, 6.02214076e23)]
    [InlineData(1234567.891234, 1234567.891)]
    [InlineData(0, 0)]
    public void ComputedNumbersKeepTenSignificantDigits(double value, double expected)
    {
        Assert.Equal(expected, SignificantDigits.Round(value));
    }

    [Fact]
    public void EveryFilterOfAKindIsReadFromTheQuery()
    {
        // CatalogKind declares the filters, CatalogRequest reads them: one without the other would throw here.
        foreach (var catalog in new[] { Snapshots.Elements, Snapshots.Compounds })
        {
            foreach (var filter in catalog.Kind.Filters)
            {
                var value = filter switch { "state" => "solid", "hazard" => "H301", _ => "1" };
                var context = new DefaultHttpContext { Request = { QueryString = new QueryString($"?{filter}={value}") } };

                Assert.Equal(2, CatalogRequest.Query(catalog, context.Request.Query).Filters.Count); // this one and has
            }
        }
    }

    [Fact]
    public void CsvFollowsRfc4180()
    {
        var records = new[]
        {
            """{"a":"plain","b":{"c":"comma, \"quote\"","d":1.50},"e":["x","y"],"f":[{"g":"ı"}],"h":true}""",
            """{"a":"two\r\nlines","b":null,"e":[],"f":null,"h":null}""",
            """{"a":"old\rMac","b":null,"e":["\n"],"f":null,"h":null}""", // a lone CR or LF also ends a line for some readers
        }.Select(json => JsonNode.Parse(json)!.AsObject()).ToArray();
        var columns = records[0].SelectMany(section => Csv.Columns(records, section.Key)).ToArray();

        var csv = new ArrayBufferWriter<byte>();
        Csv.Write(csv, columns, records.Select(record => columns.Select(column => RecordPath.At(record, column))));

        Assert.Equal(
            "a,b.c,b.d,e,f,h\r\n" +
            "plain,\"comma, \"\"quote\"\"\",1.50,x;y,\"[{\"\"g\"\":\"\"ı\"\"}]\",true\r\n" +
            "\"two\r\nlines\",,,,,\r\n" +
            "\"old\rMac\",,,\"\n\",,\r\n",
            Encoding.UTF8.GetString(csv.WrittenSpan));
    }

    [Fact]
    public void AnswersDoNotDependOnTheCultureOfTheMachine()
    {
        string List(string culture)
        {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            try
            {
                var context = new DefaultHttpContext();
                context.Request.QueryString = new QueryString("?atomic_mass_min=12.5&sort=name&format=csv&pageSize=250&fields=symbol,names,atomic_properties.atomic_mass");
                return Snapshots.Body(Snapshots.Elements.List(context.Request));
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        var english = List("en-US");
        Assert.Contains("55.845", english);
        Assert.Equal(english, List("tr-TR"));
        Assert.Equal(english, List("de-DE"));
        Assert.Equal(english, List("ar-SA"));
    }

    [Fact]
    public void SharedRecordsCanBeReadByManyRequestsAtOnce()
    {
        for (var round = 0; round < 3; round++)
        {
            var data = Snapshots.FreshElements();
            var bodies = new string[32];
            Parallel.For(0, bodies.Length, index =>
            {
                var context = new DefaultHttpContext();
                context.Request.QueryString = new QueryString("?view=full&pageSize=250");
                bodies[index] = Snapshots.Body(data.List(context.Request));
            });

            Assert.Single(bodies.Distinct());
        }
    }
}
