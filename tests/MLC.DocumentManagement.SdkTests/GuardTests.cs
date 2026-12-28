using System;
using System.Collections.Generic;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using MLC.DocumentManagement.Dataverse;
using MLC.DocumentManagement.Plugins;
using Xunit;

namespace MLC.DocumentManagement.SdkTests;

public sealed class GuardTests
{
    [Fact]
    public void AuthorsCanDeletePublishedTemplateAndChangeItsAvailability()
    {
        var deletion = new Setup(
            "mlc_template",
            "Delete",
            new EntityReference("mlc_template", Guid.NewGuid())
        );
        deletion.Service.Existing["mlc_publishedrevisionid"] = new EntityReference(
            "mlc_revision",
            Guid.NewGuid()
        );
        new RevisionGuard().Execute(deletion);
        var update = new Setup(
            "mlc_template",
            "Update",
            new Entity("mlc_template")
            {
                ["mlc_disabled"] = true,
                ["mlc_endsutc"] = DateTime.UtcNow,
            }
        );
        update.Service.Existing["mlc_publishedrevisionid"] = new EntityReference(
            "mlc_revision",
            Guid.NewGuid()
        );
        new RevisionGuard().Execute(update);
    }

    [Fact]
    public void TemplateCascadeCanDeletePublishedChildConfiguration()
    {
        var user = Guid.NewGuid();
        var parent = ContextProxy.Create(
            new Dictionary<string, object>
            {
                ["MessageName"] = "Delete",
                ["PrimaryEntityName"] = "mlc_template",
                ["UserId"] = user,
            }
        );
        var setup = new Setup(
            "mlc_folder",
            "Delete",
            new EntityReference("mlc_folder", Guid.NewGuid()),
            parent,
            user
        );
        setup.Service.RevisionStatus = "Published";
        new RevisionGuard().Execute(setup);
        Assert.Empty(setup.Service.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublicationRecognizesPlatformFramesButNotADifferentCaller(bool differentCaller)
    {
        var user = Guid.NewGuid();
        var api = ContextProxy.Create(
            new Dictionary<string, object>
            {
                ["MessageName"] = "mlc_PublishTemplate",
                ["Stage"] = 30,
                ["IsInTransaction"] = true,
                ["UserId"] = differentCaller ? Guid.NewGuid() : user,
            }
        );
        var parent = ContextProxy.Create(
            new Dictionary<string, object>
            {
                ["MessageName"] = "Update",
                ["PrimaryEntityName"] = "mlc_revision",
                ["Stage"] = 30,
                ["IsInTransaction"] = true,
                ["UserId"] = user,
                ["ParentContext"] = api,
            }
        );
        var setup = new Setup(
            "mlc_revision",
            "Update",
            new Entity("mlc_revision") { ["mlc_status"] = "Published" },
            parent,
            user
        );
        setup.Service.Existing["mlc_status"] = "Draft";
        if (differentCaller)
            Assert.Throws<InvalidPluginExecutionException>(() =>
                new RevisionGuard().Execute(setup)
            );
        else
            new RevisionGuard().Execute(setup);
    }

    [Fact]
    public void DirectPublicationIsRejected()
    {
        var setup = new Setup(
            "mlc_revision",
            "Update",
            new Entity("mlc_revision") { ["mlc_status"] = "Published" }
        );
        setup.Service.Existing["mlc_status"] = "Draft";
        Assert.Throws<InvalidPluginExecutionException>(() => new RevisionGuard().Execute(setup));
    }

    [Fact]
    public void NewRevisionMustBeDraft()
    {
        var setup = new Setup(
            "mlc_revision",
            "Create",
            new Entity("mlc_revision") { ["mlc_status"] = "Published" }
        );
        Assert.Throws<InvalidPluginExecutionException>(() => new RevisionGuard().Execute(setup));
    }

    [Fact]
    public void PublishedRevisionCannotBeDeleted()
    {
        var setup = new Setup(
            "mlc_revision",
            "Delete",
            new EntityReference("mlc_revision", Guid.NewGuid())
        );
        setup.Service.Existing["mlc_status"] = "Published";
        Assert.Throws<InvalidPluginExecutionException>(() => new RevisionGuard().Execute(setup));
    }

    [Fact]
    public void PublishedTemplateCanBeRenamed()
    {
        var setup = new Setup(
            "mlc_template",
            "Update",
            new Entity("mlc_template") { ["mlc_name"] = "Customer folders (EU)" }
        );
        setup.Service.Existing["mlc_publishedrevisionid"] = new EntityReference(
            "mlc_revision",
            Guid.NewGuid()
        );
        new RevisionGuard().Execute(setup);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(201)]
    public void TemplateNameMustBeOneTo200Characters(object? name)
    {
        var setup = new Setup(
            "mlc_template",
            "Update",
            new Entity("mlc_template")
            {
                ["mlc_name"] = name is int length ? new string('n', length) : name,
            }
        );
        var error = Assert.Throws<InvalidPluginExecutionException>(() =>
            new RevisionGuard().Execute(setup)
        );
        Assert.Equal("Enter a template name of 200 characters or fewer.", error.Message);
    }

    [Fact]
    public void DirectPublishedPointerIsRejected()
    {
        var setup = new Setup(
            "mlc_template",
            "Update",
            new Entity("mlc_template")
            {
                ["mlc_publishedrevisionid"] = new EntityReference("mlc_revision", Guid.NewGuid()),
            }
        );
        Assert.Throws<InvalidPluginExecutionException>(() => new RevisionGuard().Execute(setup));
    }

    [Fact]
    public void PublishedChildIsImmutable()
    {
        var setup = new Setup(
            "mlc_folder",
            "Update",
            new Entity("mlc_folder") { ["mlc_expression"] = "Changed" }
        );
        setup.Service.Existing["mlc_revisionid"] = new EntityReference(
            "mlc_revision",
            setup.Service.RevisionId
        );
        setup.Service.RevisionStatus = "Published";
        Assert.Throws<InvalidPluginExecutionException>(() => new RevisionGuard().Execute(setup));
    }

    [Fact]
    public void DraftChildTouchesAggregateWithExpectedVersion()
    {
        var setup = new Setup(
            "mlc_folder",
            "Update",
            new Entity("mlc_folder") { ["mlc_expression"] = "Changed" }
        );
        setup.Service.Existing["mlc_revisionid"] = new EntityReference(
            "mlc_revision",
            setup.Service.RevisionId
        );
        new RevisionGuard().Execute(setup);
        var update = Assert.IsType<UpdateRequest>(Assert.Single(setup.Service.Requests));
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.Equal("73", update.Target.RowVersion);
        Assert.Equal(setup.Service.RevisionId, update.Target.Id);
        Assert.True(update.Target.Contains("mlc_editstamp"));
    }

    [Fact]
    public void ChildCannotBeReparentedAcrossRevisions()
    {
        var setup = new Setup(
            "mlc_folder",
            "Update",
            new Entity("mlc_folder")
            {
                ["mlc_revisionid"] = new EntityReference("mlc_revision", Guid.NewGuid()),
            }
        );
        setup.Service.Existing["mlc_revisionid"] = new EntityReference(
            "mlc_revision",
            setup.Service.RevisionId
        );
        Assert.Throws<InvalidPluginExecutionException>(() => new RevisionGuard().Execute(setup));
    }

    [Fact]
    public void JsonReaderEnforcesDepthQuota()
    {
        var nested = "{\"All\":true,\"Conditions\":[],\"Groups\":[]}";
        for (int i = 0; i < 40; i++)
            nested = "{\"All\":true,\"Conditions\":[],\"Groups\":[" + nested + "]}";
        Assert.ThrowsAny<Exception>(() => JsonWire.Read<GroupDto>(nested));
    }

    [Fact]
    public void StateRowsRejectDirectEditsEvenWithTableRights()
    {
        var setup = new Setup("mlc_operation", "Update", new Entity("mlc_operation"));
        Assert.Throws<InvalidPluginExecutionException>(() => new StateGuard().Execute(setup));
    }

    [Fact]
    public void StateGuardRequiresMarkedSameIdentityWorkerApi()
    {
        var user = Guid.NewGuid();
        var parent = ContextProxy.Create(
            new Dictionary<string, object>
            {
                ["MessageName"] = "mlc_DocumentWorker",
                ["UserId"] = user,
                ["SharedVariables"] = new ParameterCollection
                {
                    [DocumentWorkerApi.InternalWrite] = true,
                },
            }
        );
        new StateGuard().Execute(
            new Setup("mlc_operation", "Update", new Entity("mlc_operation"), parent, user)
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new StateGuard().Execute(
                new Setup(
                    "mlc_operation",
                    "Update",
                    new Entity("mlc_operation"),
                    parent,
                    Guid.NewGuid()
                )
            )
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new StateGuard().Execute(
                new Setup("mlc_attempt", "Update", new Entity("mlc_attempt"), parent, user)
            )
        );
    }

    [Fact]
    public void CatalogCannotForgeAppliedPolicyOrChangePhysicalDestination()
    {
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Setup(
                    "mlc_library",
                    "Update",
                    new Entity("mlc_library") { ["mlc_policyapplied"] = true }
                )
            )
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Setup(
                    "mlc_library",
                    "Update",
                    new Entity("mlc_library") { ["mlc_listid"] = Guid.NewGuid().ToString() }
                )
            )
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Setup(
                    "mlc_library",
                    "Create",
                    new Entity("mlc_library") { ["mlc_policyapplied"] = true }
                )
            )
        );
    }

    [Fact]
    public void SecurityConfigurationRequiresServerApiParent()
    {
        foreach (var table in new[] { "mlc_policy", "mlc_teamregistration" })
            Assert.Throws<InvalidPluginExecutionException>(() =>
                new CatalogGuard().Execute(new Setup(table, "Update", new Entity(table)))
            );
        var user = Guid.NewGuid();
        var parent = ContextProxy.Create(
            new Dictionary<string, object>
            {
                ["MessageName"] = "mlc_SecurityAdmin",
                ["UserId"] = user,
                ["SharedVariables"] = new ParameterCollection
                {
                    [DocumentWorkerApi.InternalWrite] = true,
                },
            }
        );
        new CatalogGuard().Execute(
            new Setup("mlc_policy", "Update", new Entity("mlc_policy"), parent, user)
        );
        new CatalogGuard().Execute(
            new Setup(
                "mlc_teamregistration",
                "Update",
                new Entity("mlc_teamregistration") { ["mlc_status"] = "Revoking" },
                parent,
                user
            )
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Setup("mlc_policy", "Update", new Entity("mlc_policy"), parent, Guid.NewGuid())
            )
        );
    }

    [Fact]
    public void BulkDirectStateAndCatalogWritesFailClosed()
    {
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new StateGuard().Execute(
                new Setup("mlc_operation", "CreateMultiple", new Entity("mlc_operation"))
            )
        );
        Assert.Throws<InvalidPluginExecutionException>(() =>
            new CatalogGuard().Execute(
                new Setup("mlc_library", "UpdateMultiple", new Entity("mlc_library"))
            )
        );
    }

    [Fact]
    public void CatalogApiMarksContextBeforeServiceFactoryCapturesIt()
    {
        var setup = new CatalogSetup();
        Assert.Throws<NotSupportedException>(() => new CatalogAdminApi().Execute(setup));
        Assert.True(setup.MarkedAtServiceCreation);
    }

    private sealed class CatalogSetup : IServiceProvider, IOrganizationServiceFactory
    {
        private readonly ParameterCollection shared = new ParameterCollection();
        private readonly Guid user = Guid.NewGuid();
        public bool MarkedAtServiceCreation;

        public object GetService(Type type) =>
            type == typeof(IPluginExecutionContext)
                ? ContextProxy.Create(
                    new Dictionary<string, object>
                    {
                        ["UserId"] = user,
                        ["IsInTransaction"] = true,
                        ["SharedVariables"] = shared,
                        ["InputParameters"] = new ParameterCollection
                        {
                            ["Request"] = "{\"Command\":\"Inspect\",\"Key\":\"catalogprobe:test\"}",
                        },
                    }
                )
                : this;

        public IOrganizationService CreateOrganizationService(Guid? id)
        {
            Assert.Equal(user, id);
            MarkedAtServiceCreation =
                shared.Contains(DocumentWorkerApi.InternalWrite)
                && shared[DocumentWorkerApi.InternalWrite] is bool marker
                && marker;
            return new FakeService();
        }
    }

    private sealed class Setup : IServiceProvider, IOrganizationServiceFactory
    {
        public FakeService Service { get; } = new FakeService();
        private readonly IPluginExecutionContext context;

        public Setup(
            string table,
            string message,
            object target,
            IPluginExecutionContext? parent = null,
            Guid? user = null
        )
        {
            if (target is Entity entity)
                entity.Id = Guid.NewGuid();
            var properties = new Dictionary<string, object>
            {
                ["Stage"] = 20,
                ["IsInTransaction"] = true,
                ["UserId"] = user ?? Guid.NewGuid(),
                ["PrimaryEntityName"] = table,
                ["MessageName"] = message,
                ["InputParameters"] = new ParameterCollection { ["Target"] = target },
            };
            if (parent != null)
                properties["ParentContext"] = parent;
            context = ContextProxy.Create(properties);
            Service.Existing = new Entity(
                table,
                target is Entity e ? e.Id : ((EntityReference)target).Id
            );
        }

        public object GetService(Type type) =>
            type == typeof(IPluginExecutionContext) ? context : this;

        public IOrganizationService CreateOrganizationService(Guid? userId)
        {
            Assert.NotNull(userId);
            Assert.NotEqual(Guid.Empty, userId);
            return Service;
        }
    }

    internal sealed class ContextProxy : RealProxy
    {
        private readonly IDictionary<string, object> properties;

        private ContextProxy(IDictionary<string, object> properties)
            : base(typeof(IPluginExecutionContext))
        {
            this.properties = properties;
        }

        public static IPluginExecutionContext Create(IDictionary<string, object> properties) =>
            (IPluginExecutionContext)new ContextProxy(properties).GetTransparentProxy();

        public override IMessage Invoke(IMessage message)
        {
            var call = (IMethodCallMessage)message;
            properties.TryGetValue(call.MethodName.Substring(4), out var value);
            if (
                value == null
                && call.MethodBase is System.Reflection.MethodInfo method
                && method.ReturnType.IsValueType
            )
                value = Activator.CreateInstance(method.ReturnType);
            return new ReturnMessage(value, null, 0, call.LogicalCallContext, call);
        }
    }

    private sealed class FakeService : IOrganizationService
    {
        public Entity Existing = null!;
        public Guid RevisionId { get; } = Guid.NewGuid();
        public string RevisionStatus = "Draft";
        public List<OrganizationRequest> Requests { get; } = new List<OrganizationRequest>();

        public Entity Retrieve(string name, Guid id, ColumnSet columns) =>
            id == RevisionId
                ? new Entity("mlc_revision", id)
                {
                    RowVersion = "73",
                    ["mlc_status"] = RevisionStatus,
                }
                : Existing;

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            Requests.Add(request);
            return new UpdateResponse();
        }

        public Guid Create(Entity entity) => throw new NotSupportedException();

        public void Update(Entity entity) => throw new NotSupportedException();

        public void Delete(string name, Guid id) => throw new NotSupportedException();

        public EntityCollection RetrieveMultiple(QueryBase query) =>
            throw new NotSupportedException();

        public void Associate(
            string name,
            Guid id,
            Relationship relationship,
            EntityReferenceCollection rows
        ) => throw new NotSupportedException();

        public void Disassociate(
            string name,
            Guid id,
            Relationship relationship,
            EntityReferenceCollection rows
        ) => throw new NotSupportedException();
    }
}
