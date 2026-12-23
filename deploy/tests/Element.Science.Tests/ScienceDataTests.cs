using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;

namespace Element.Science.Tests;

/// <summary>The service must not start with part of its data: a table with a missing element looks right and is wrong.</summary>
public sealed class ScienceDataTests : IDisposable
{
    private const string ElementFile = "scientific-elements.json";
    private const string CompoundFile = "scientific-compounds.json";

    private readonly string _folder = Directory.CreateTempSubdirectory("science-data-").FullName;

    public ScienceDataTests()
    {
        foreach (var file in new[] { ElementFile, CompoundFile, "openapi.json" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Data", file), Path.Combine(_folder, file));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Complete_files_load() => new ScienceData(_folder).Elements.Records.Should().HaveCount(118);

    [Theory]
    [InlineData(117)]
    [InlineData(119)]
    public void Any_other_number_of_elements_stops_the_start(int count)
    {
        var elements = Read(ElementFile);
        Write(ElementFile, count < elements.Count ? elements.Take(count) : elements.Append(elements[0]));

        Loading().Should().Throw<InvalidDataException>().WithMessage($"Expected 118 elements, found {count}.");
    }

    [Theory]
    [InlineData(ElementFile)]
    [InlineData(CompoundFile)]
    public void A_file_without_records_stops_the_start(string file)
    {
        Write(file, []);

        Loading().Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData(ElementFile)]
    [InlineData(CompoundFile)]
    [InlineData("openapi.json")]
    public void A_missing_file_stops_the_start(string file)
    {
        File.Delete(Path.Combine(_folder, file));

        Loading().Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void A_file_that_was_cut_off_stops_the_start()
    {
        var path = Path.Combine(_folder, CompoundFile);
        File.WriteAllText(path, File.ReadAllText(path)[..100_000]);

        Loading().Should().Throw<JsonException>();
    }

    private Action Loading() => () => _ = new ScienceData(_folder);

    private JsonArray Read(string file) => JsonNode.Parse(File.ReadAllBytes(Path.Combine(_folder, file)))!.AsArray();

    private void Write(string file, IEnumerable<JsonNode?> records) =>
        File.WriteAllText(Path.Combine(_folder, file), JsonSerializer.Serialize(records));
}
