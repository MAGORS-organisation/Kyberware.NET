using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Apps;

/// <summary>A registered app as the server answered, and the domain ids it did not pair.</summary>
/// <param name="App">The app.</param>
/// <param name="DroppedDomainIds">
/// The sent domain ids the server left out of <c>domain_ids</c> because they are not domains of the
/// workspace (<see cref="AppOperations.DroppedDomainIds"/>); empty when it paired every one.
/// </param>
internal sealed record AppRegistration(AppResponse App, IReadOnlyList<Guid> DroppedDomainIds);
