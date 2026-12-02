using System.Runtime.CompilerServices;

// The outbox claim is internal to the dispatcher; the integration tests exercise it directly
// against PostgreSQL with the production retry-on-failure strategy.
[assembly: InternalsVisibleTo("ContentService.Integration.Tests")]
