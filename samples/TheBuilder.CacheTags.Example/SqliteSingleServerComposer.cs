using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.Sync;
using Umbraco.Cms.Infrastructure.DependencyInjection;

namespace TheBuilder.CacheTags.Example;

/// <summary>
///     On SQLite the sample is always one server, so it says so rather than letting Umbraco elect a
///     role. An elected role brings Umbraco's TouchServerJob, which writes <c>umbracoServer</c> 15
///     seconds after start, in the middle of the first start's seeding. On Umbraco 17.8 and later,
///     a commit from another connection between a SQLite transaction's first read and its first
///     write leaves that transaction on an old snapshot (<c>SQLITE_BUSY_SNAPSHOT</c>), and Umbraco
///     retries it for minutes: the seeder stalled on whichever save it was making. The two-server
///     sample runs on SQL Server and keeps the election.
/// </summary>
public sealed class SqliteSingleServerComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        if (builder.Config.GetConnectionString("umbracoDbDSN_ProviderName") == "Microsoft.Data.Sqlite")
        {
            builder.SetServerRegistrar<SingleServerRoleAccessor>();
        }
    }
}
