namespace Kyberware.ContractTests.Released;

/// <summary>From <c>1.0.0-b1</c>, a stable interface changes only by the rules of <c>docs/api-stability.md</c>.</summary>
[Collection(ControlApiTests.Name)]
public sealed class ReleasedContractTests(OpenApiDocumentFixture api)
{
    private const string Update =
        $"Run {ReleasedContract.UpdateVariable}=1 dotnet run --project tests/Kyberware.ContractTests -c Release, and look at the difference.";

    private static readonly string Document = Path.Combine(RepositoryLayout.Root, "src", "Kyberware.Control", "openapi", "kyberware-control.json");

    [Fact]
    public void TheCommittedDocument_IsTheServedOne()
    {
        string served = ReleasedContract.Text(ReleasedContract.WithoutServers(api.Document));

        if (ReleasedContract.IsUpdate)
        {
            File.WriteAllText(Document, served);
            Assert.Fail($"{Document} is written. Run the tests again without {ReleasedContract.UpdateVariable}.");
        }

        Assert.True(
            served == File.ReadAllText(Document).ReplaceLineEndings("\n"),
            $"The control plane serves a different OpenAPI document than openapi/kyberware-control.json has. {Update}");
    }
}
