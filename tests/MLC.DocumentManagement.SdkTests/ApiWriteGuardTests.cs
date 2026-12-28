using System;
using System.Collections.Generic;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using MLC.DocumentManagement.Plugins;
using Xunit;

namespace MLC.DocumentManagement.SdkTests;

public sealed class ApiWriteGuardTests
{
    private sealed class Provider : IServiceProvider
    {
        private readonly IPluginExecutionContext context;

        public Provider(IPluginExecutionContext context)
        {
            this.context = context;
        }

        public object GetService(Type type) => context;
    }

    private static IPluginExecutionContext Context(Dictionary<string, object> p) =>
        GuardTests.ContextProxy.Create(p);

    [Theory]
    [InlineData("Create", "mlc_CatalogAdmin")]
    [InlineData("Update", "mlc_ManageWork")]
    [InlineData("Create", "mlc_DocumentWorker")]
    [InlineData("Update", "mlc_DocumentWorker")]
    [InlineData("Update", "mlc_RuntimeAdmin")]
    [InlineData("Create", "mlc_SecurityAdmin")]
    public void ExactApiTransportAllowsSingleTargetWrites(string message, string api)
    {
        new StateGuard().Execute(new Provider(Setup("valid", message, api)));
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("no-tag")]
    [InlineData("wrong-caller")]
    [InlineData("wrong-correlation")]
    [InlineData("wrong-api")]
    [InlineData("wrong-api-stage")]
    [InlineData("async-api")]
    [InlineData("outside-transaction")]
    [InlineData("changed-request")]
    [InlineData("changed-target")]
    [InlineData("changed-table")]
    [InlineData("wrong-intermediate")]
    [InlineData("wrong-guard-stage")]
    [InlineData("bulk")]
    [InlineData("delete")]
    public void ForgedOrMismatchedTransportFailsClosed(string variant)
    {
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new StateGuard().Execute(new Provider(Setup(variant, "Update", "mlc_ManageWork")))
        );
    }

    [Fact]
    public void ReceiptsRemainAppendOnly()
    {
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new StateGuard().Execute(
                new Provider(Setup("valid", "Update", "mlc_DocumentWorker", "mlc_attempt"))
            )
        );
    }

    [Fact]
    public void CatalogAllowsTrustedSingleWrite()
    {
        new CatalogGuard().Execute(
            new Provider(Setup("valid", "Create", "mlc_CatalogAdmin", "mlc_site"))
        );
    }

    [Fact]
    public void CatalogPhysicalIdentitiesRemainImmutable()
    {
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Provider(Setup("immutable", "Update", "mlc_CatalogAdmin", "mlc_library"))
            )
        );
    }

    [Theory]
    [InlineData("mlc_RecoverWorker", "mlc_operation")]
    [InlineData("mlc_RecoverWorker", "mlc_library")]
    public void TheRemovedRecoveryApiAuthorizesNothing(string api, string table)
    {
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new StateGuard().Execute(new Provider(Setup("valid", "Update", api, table)))
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(new Provider(Setup("valid", "Update", api, table)))
        );
    }

    [Fact]
    public void SitePrimaryKeyIsNotALibraryParentReference()
    {
        new CatalogGuard().Execute(
            new Provider(Setup("primary", "Update", "mlc_CatalogAdmin", "mlc_site"))
        );
    }

    [Fact]
    public void LibraryParentRemainsImmutable()
    {
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Provider(Setup("site-parent", "Update", "mlc_CatalogAdmin", "mlc_library"))
            )
        );
    }

    [Fact]
    public void IdentityBackfillRequiresItsExactAuthorizedCommand()
    {
        new CatalogGuard().Execute(
            new Provider(Setup("identity-upgrade", "Update", "mlc_CatalogAdmin", "mlc_site"))
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Provider(Setup("identity-edit", "Update", "mlc_CatalogAdmin", "mlc_site"))
            )
        );
    }

    [Theory]
    [InlineData("mlc_library", "mlc_entryurl")]
    [InlineData("mlc_site", "mlc_url")]
    [InlineData("mlc_site", "mlc_identity")]
    public void RepointMayChangeOnlyAddresses(string table, string field)
    {
        new CatalogGuard().Execute(
            new Provider(Setup("repoint:" + field, "Update", "mlc_DocumentWorker", table))
        );
    }

    [Theory]
    [InlineData("repoint:mlc_listid", "mlc_DocumentWorker", "mlc_library")]
    [InlineData("repoint:mlc_entryid", "mlc_DocumentWorker", "mlc_library")]
    [InlineData("repoint:mlc_webid", "mlc_DocumentWorker", "mlc_site")]
    [InlineData("repoint:mlc_collectionid", "mlc_DocumentWorker", "mlc_site")]
    [InlineData("probe:mlc_entryurl", "mlc_DocumentWorker", "mlc_library")]
    [InlineData("admin:mlc_entryurl", "mlc_CatalogAdmin", "mlc_library")]
    [InlineData("admin:mlc_url", "mlc_SecurityAdmin", "mlc_site")]
    public void AddressesChangeOnlyThroughAVerifiedRepoint(string variant, string api, string table)
    {
        var error = Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(new Provider(Setup(variant, "Update", api, table)))
        );
        Assert.DoesNotContain("register a new destination", error.Message);
    }

    [Theory]
    [InlineData("RemoveLibrary", "mlc_library")]
    [InlineData("RemoveSite", "mlc_site")]
    public void CatalogRowsAreDeletedOnlyByRemove(string command, string table)
    {
        new CatalogGuard().Execute(
            new Provider(Setup("remove:" + command, "Delete", "mlc_CatalogAdmin", table))
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Provider(Setup("remove:Approve", "Delete", "mlc_CatalogAdmin", table))
            )
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Provider(Setup("remove:" + command, "Delete", "mlc_DocumentWorker", table))
            )
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Provider(Setup("direct", "Delete", "mlc_CatalogAdmin", table))
            )
        );
        // Only the row the request names.
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Provider(
                    Setup("remove:" + command + "-other", "Delete", "mlc_CatalogAdmin", table)
                )
            )
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Provider(
                    Setup(
                        "remove:" + (command == "RemoveSite" ? "RemoveLibrary" : "RemoveSite"),
                        "Delete",
                        "mlc_CatalogAdmin",
                        table
                    )
                )
            )
        );
    }

    [Fact]
    public void RemoveTransportDeletesOnlyTheRowItNames()
    {
        var library = Guid.NewGuid();
        var api = Context(
            new Dictionary<string, object>
            {
                ["Stage"] = 30,
                ["Mode"] = 0,
                ["IsInTransaction"] = true,
                ["UserId"] = Guid.NewGuid(),
                ["CorrelationId"] = Guid.NewGuid(),
                ["MessageName"] = "mlc_CatalogAdmin",
                ["InputParameters"] = new ParameterCollection
                {
                    ["Request"] =
                        "{\"Command\":\"RemoveLibrary\",\"CatalogId\":\"" + library + "\"}",
                },
                ["SharedVariables"] = new ParameterCollection
                {
                    [DocumentWorkerApi.InternalWrite] = true,
                },
            }
        );
        var inner = new Capture();
        var service = new ApiWriteService(inner, api);
        DeleteRequest Delete(string table, Guid id) =>
            new DeleteRequest { Target = new EntityReference(table, id) };
        foreach (
            var refused in new[]
            {
                Delete("mlc_library", Guid.NewGuid()),
                Delete("mlc_site", library),
                Delete("mlc_operation", library),
                Delete("mlc_policy", Guid.NewGuid()),
            }
        )
            Assert.Throws<InvalidPluginExecutionException>(() => service.Execute(refused));
        Assert.Null(inner.Last);
        var allowed = Delete("mlc_library", library);
        service.Execute(allowed);
        Assert.Same(allowed, inner.Last);
    }

    private static IPluginExecutionContext Setup(
        string variant,
        string message,
        string apiName,
        string table = "mlc_operation"
    )
    {
        var user = Guid.NewGuid();
        var correlation = Guid.NewGuid();
        var target = new Entity(table, Guid.NewGuid());
        if (variant == "primary")
            target[table + "id"] = target.Id;
        if (variant == "identity-upgrade" || variant == "identity-edit")
            target["mlc_collectionid"] = Guid.NewGuid().ToString();
        if (variant == "site-parent")
            target["mlc_siteid"] = Guid.NewGuid();
        if (variant == "immutable")
            target["mlc_listid"] = Guid.NewGuid().ToString();
        if (variant.Contains(":") && !variant.StartsWith("remove:", StringComparison.Ordinal))
            target[variant.Substring(variant.IndexOf(':') + 1)] = "changed";
        var input = new ParameterCollection
        {
            ["Request"] = "{\"Command\":\"Cancel\",\"Key\":\"catalogprobe:test\"}",
        };
        if (variant == "identity-upgrade")
            input["Request"] = "{\"Command\":\"CompleteSiteIdentity\"}";
        if (variant.StartsWith("repoint:", StringComparison.Ordinal))
            input["Request"] = "{\"Command\":\"Complete\",\"Key\":\"catalogprobe:repoint:abc\"}";
        if (variant.StartsWith("remove:", StringComparison.Ordinal))
            input["Request"] =
                "{\"Command\":\""
                + variant.Substring(7).Replace("-other", "")
                + "\",\"CatalogId\":\""
                + (
                    variant.EndsWith("-other", StringComparison.Ordinal)
                        ? Guid.NewGuid()
                        : target.Id
                )
                + "\"}";
        if (variant.StartsWith("probe:", StringComparison.Ordinal))
            input["Request"] = "{\"Command\":\"Complete\",\"Key\":\"catalogprobe:abc\"}";
        var apiValues = new Dictionary<string, object>
        {
            ["Stage"] = 30,
            ["Mode"] = 0,
            ["IsInTransaction"] = true,
            ["UserId"] = user,
            ["CorrelationId"] = correlation,
            ["MessageName"] = apiName,
            ["InputParameters"] = input,
            ["SharedVariables"] = new ParameterCollection(),
        };
        var api = Context(apiValues);
        string operation =
            message == "Delete" ? "Delete"
            : message.StartsWith("Create", StringComparison.Ordinal) ? "Create"
            : "Update";
        string tag = ApiWriteService.Tag(api, operation, target);
        if (variant == "wrong-caller")
            apiValues["UserId"] = Guid.NewGuid();
        if (variant == "wrong-correlation")
            apiValues["CorrelationId"] = Guid.NewGuid();
        if (variant == "wrong-api")
            apiValues["MessageName"] = "other_Api";
        if (variant == "wrong-api-stage")
            apiValues["Stage"] = 20;
        if (variant == "async-api")
            apiValues["Mode"] = 1;
        if (variant == "outside-transaction")
            apiValues["IsInTransaction"] = false;
        if (variant == "changed-request")
            input["Request"] = "different";
        if (variant == "changed-target")
            target.Id = Guid.NewGuid();
        var platform = Context(
            new Dictionary<string, object>
            {
                ["Stage"] = 30,
                ["Mode"] = 0,
                ["IsInTransaction"] = true,
                ["UserId"] = user,
                ["CorrelationId"] = correlation,
                ["MessageName"] = variant == "wrong-intermediate" ? "Execute" : operation,
                ["PrimaryEntityName"] = table,
                ["SharedVariables"] = new ParameterCollection(),
                ["ParentContext"] = api,
            }
        );
        var inputs = new ParameterCollection { ["Target"] = target };
        if (message == "Delete")
            inputs["Target"] = target.ToEntityReference();
        if (message.EndsWith("Multiple", StringComparison.Ordinal) || variant == "bulk")
        {
            var rows = new EntityCollection();
            rows.Entities.Add(target);
            if (variant == "bulk")
            {
                rows.Entities.Add(new Entity(table, Guid.NewGuid()));
                message = "UpdateMultiple";
            }
            inputs = new ParameterCollection { ["Targets"] = rows };
        }
        var shared = new ParameterCollection();
        if (variant != "no-tag")
            shared["tag"] = tag;
        var values = new Dictionary<string, object>
        {
            ["Stage"] = variant == "wrong-guard-stage" ? 10 : 20,
            ["IsInTransaction"] = true,
            ["UserId"] = user,
            ["CorrelationId"] = correlation,
            ["MessageName"] = variant == "delete" ? "Delete" : message,
            ["PrimaryEntityName"] = variant == "changed-table" ? "mlc_claim" : table,
            ["SharedVariables"] = shared,
            ["InputParameters"] = inputs,
        };
        if (variant != "direct")
            values["ParentContext"] = platform;
        return Context(values);
    }

    [Fact]
    public void TransportPreservesConcurrencyAndRequiresLocallyValidatedContext()
    {
        var shared = new ParameterCollection();
        var api = Context(
            new Dictionary<string, object>
            {
                ["Stage"] = 30,
                ["Mode"] = 0,
                ["IsInTransaction"] = true,
                ["UserId"] = Guid.NewGuid(),
                ["CorrelationId"] = Guid.NewGuid(),
                ["MessageName"] = "mlc_ManageWork",
                ["InputParameters"] = new ParameterCollection { ["Request"] = "{}" },
                ["SharedVariables"] = shared,
            }
        );
        var inner = new Capture();
        var service = new ApiWriteService(inner, api);
        var target = new Entity("mlc_operation", Guid.NewGuid()) { RowVersion = "123" };
        var request = new UpdateRequest
        {
            Target = target,
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
        };
        Assert.Throws<InvalidPluginExecutionException>(() => service.Execute(request));
        Assert.Null(inner.Last);
        shared[DocumentWorkerApi.InternalWrite] = true;
        service.Execute(request);
        Assert.Same(request, inner.Last);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
        Assert.Equal("123", request.Target.RowVersion);
        Assert.Equal(ApiWriteService.Tag(api, "Update", target), request["tag"]);
    }

    private sealed class Capture : IOrganizationService
    {
        public OrganizationRequest? Last;

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            Last = request;
            return new UpdateResponse();
        }

        public Guid Create(Entity entity) => throw new NotSupportedException();

        public void Update(Entity entity) => throw new NotSupportedException();

        public void Delete(string name, Guid id) => throw new NotSupportedException();

        public Entity Retrieve(string name, Guid id, ColumnSet columns) =>
            throw new NotSupportedException();

        public EntityCollection RetrieveMultiple(QueryBase query) =>
            throw new NotSupportedException();

        public void Associate(
            string name,
            Guid id,
            Relationship r,
            EntityReferenceCollection rows
        ) => throw new NotSupportedException();

        public void Disassociate(
            string name,
            Guid id,
            Relationship r,
            EntityReferenceCollection rows
        ) => throw new NotSupportedException();
    }
}
