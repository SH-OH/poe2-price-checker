using System.Text.Json;
using Poe2PriceChecker.Core.Builds;

namespace Poe2PriceChecker.Core.Tests;

public class BuildCharacterTests
{
    [Fact]
    public void CharactersOnTheSameBuildKeepTheirOwnLevelAndChecks()
    {
        var characters = new List<BuildCharacter>();
        var first = BuildCharacters.Add(characters, "zoo", 60);
        var second = BuildCharacters.Add(characters, "zoo", 1);
        first.Done.Add("zoo/1/a");

        Assert.Equal(("zoo", "zoo-2"), (first.Id, second.Id));
        Assert.Equal((60, 1), (first.Level, second.Level));
        Assert.Empty(second.Done);
        Assert.Equal("동물원", first.DisplayName("동물원"));
        Assert.Equal("동물원 2", second.DisplayName("동물원"));
        second.Name = "부캐";
        Assert.Equal("부캐", second.DisplayName("동물원"));
    }

    [Fact]
    public void AddReusesAFreeIdAndClampsTheLevel()
    {
        var characters = new List<BuildCharacter>();
        BuildCharacters.Add(characters, "zoo", 1);
        BuildCharacters.Add(characters, "zoo", 1);
        characters.RemoveAt(0);

        var added = BuildCharacters.Add(characters, "zoo", 300);

        Assert.Equal("zoo", added.Id);
        Assert.Equal(100, added.Level);
    }

    [Fact]
    public void SharedProgressIsSplitByBuild()
    {
        var characters = BuildCharacters.FromShared("zoo", 60, ["ice/14/할 일", "ice/40/passive/123", "ice/quest/a1", "zoo/quest/a1", "망가진 줄"]);

        Assert.Equal(["zoo", "ice"], characters.Select(character => character.BuildId));
        Assert.Equal([60, 40], characters.Select(character => character.Level));
        Assert.Equal(["zoo/quest/a1"], characters[0].Done);
        Assert.Equal(3, characters[1].Done.Count);
    }

    [Fact]
    public void NothingSharedMeansNoCharacters() => Assert.Empty(BuildCharacters.FromShared(null, 1, []));

    [Fact]
    public void SurvivesSaving()
    {
        var saved = new BuildCharacter { Id = "zoo-2", BuildId = "zoo", Name = "부캐", Level = 33, Tab = "Gear", Done = ["zoo/1/a"] };

        var loaded = JsonSerializer.Deserialize<BuildCharacter>(JsonSerializer.Serialize(saved))!;

        Assert.Equal((saved.Id, saved.BuildId, saved.Name, saved.Level, saved.Tab), (loaded.Id, loaded.BuildId, loaded.Name, loaded.Level, loaded.Tab));
        Assert.Equal(saved.Done, loaded.Done);
    }

    [Fact]
    public void AtlasChecksCanBeCopiedFromAnotherCharacter()
    {
        var first = new BuildCharacter { Id = "a", Done = ["atlas/core/1", "atlas/core/2", "ice-shot-deadeye/1/할 일"] };
        var second = new BuildCharacter { Id = "b", Done = ["atlas/core/9", "other/1/할 일"] };

        Assert.True(first.HasAtlas);
        second.CopyAtlasFrom(first);

        Assert.Equal(["atlas/core/1", "atlas/core/2", "other/1/할 일"], second.Done.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("HasAtlas", System.Text.Json.JsonSerializer.Serialize(second));
    }
}
