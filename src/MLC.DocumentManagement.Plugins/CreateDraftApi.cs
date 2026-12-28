using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using MLC.DocumentManagement.Conditions;
using MLC.DocumentManagement.Dataverse;

namespace MLC.DocumentManagement.Plugins;

public sealed class CreateDraftApi : IPlugin
{
    public void Execute(IServiceProvider provider)
    {
        var context = (IPluginExecutionContext)provider.GetService(typeof(IPluginExecutionContext));
        if (!context.IsInTransaction)
            throw new InvalidPluginExecutionException("Draft save requires a transaction.");
        var service = (
            (IOrganizationServiceFactory)provider.GetService(typeof(IOrganizationServiceFactory))
        ).CreateOrganizationService(context.InitiatingUserId);
        var draft = JsonWire.Read<DraftDto>((string)context.InputParameters["Request"]);
        // Validates the whole draft before anything is written, as Preview does (spec 6.3).
        try
        {
            DraftTemplate.Build(service, draft);
        }
        catch (EvaluationBlockedException error)
        {
            throw new InvalidPluginExecutionException(error.Message);
        }
        Guid templateId;
        if (!string.IsNullOrEmpty(draft.TemplateId))
        {
            if (!Guid.TryParse(draft.TemplateId, out templateId) || templateId == Guid.Empty)
                throw new InvalidPluginExecutionException("Select a valid template.");
            var template = service.Retrieve("mlc_template", templateId, new ColumnSet("mlc_table"));
            if (template.GetAttributeValue<string>("mlc_table") != draft.Table)
                throw new InvalidPluginExecutionException("Template belongs to another table.");
        }
        else
        {
            if (!string.IsNullOrEmpty(draft.RevisionId))
                throw new InvalidPluginExecutionException(
                    "Select the template that owns this revision."
                );
            if (string.IsNullOrWhiteSpace(draft.Name) || draft.Name!.Trim().Length > 200)
                throw new InvalidPluginExecutionException(
                    "Enter a template name of 200 characters or fewer."
                );
            templateId = service.Create(
                new Entity("mlc_template")
                {
                    ["mlc_name"] = draft.Name.Trim(),
                    ["mlc_table"] = draft.Table,
                }
            );
        }
        var revisions = new QueryExpression("mlc_revision")
        {
            ColumnSet = new ColumnSet("mlc_version", "mlc_status"),
            TopCount = 1,
        };
        revisions.Criteria.AddCondition("mlc_templateid", ConditionOperator.Equal, templateId);
        revisions.AddOrder("mlc_version", OrderType.Descending);
        var latest = service.RetrieveMultiple(revisions).Entities.SingleOrDefault();
        Entity? basis = null;
        if (!string.IsNullOrEmpty(draft.RevisionId))
        {
            if (
                !Guid.TryParse(draft.RevisionId, out var basisId)
                || string.IsNullOrEmpty(draft.RowVersion)
            )
                throw new InvalidPluginExecutionException("Reload the revision before saving.");
            basis = service.Retrieve(
                "mlc_revision",
                basisId,
                new ColumnSet("mlc_templateid", "mlc_status")
            );
            if (
                basis.GetAttributeValue<EntityReference>("mlc_templateid")?.Id != templateId
                || basis.RowVersion != draft.RowVersion
            )
                throw new InvalidPluginExecutionException(
                    "This revision changed. Reload it before saving to avoid overwriting another edit."
                );
        }
        Guid revisionId;
        if (latest?.GetAttributeValue<string>("mlc_status") == "Draft")
        {
            if (
                basis == null
                || basis.Id != latest.Id
                || basis.GetAttributeValue<string>("mlc_status") != "Draft"
            )
                throw new InvalidPluginExecutionException(
                    "A working draft already exists. Load the latest revision to continue editing it."
                );
            revisionId = basis.Id;
            service.Execute(
                new UpdateRequest
                {
                    Target = new Entity("mlc_revision", revisionId)
                    {
                        RowVersion = draft.RowVersion,
                        ["mlc_editstamp"] = Guid.NewGuid().ToString("N"),
                    },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                }
            );
            // Replace only this mutable draft's normalized tree in the same transaction.
            var store = new TemplateStore(service);
            foreach (
                var table in new[]
                {
                    "mlc_condition",
                    "mlc_documentconditiongroup",
                    "mlc_folder",
                    "mlc_destination",
                    "mlc_source",
                }
            )
            foreach (var child in store.Children(table, revisionId, table + "id"))
                service.Delete(table, child.Id);
        }
        else
        {
            if (basis?.GetAttributeValue<string>("mlc_status") == "Draft")
                throw new InvalidPluginExecutionException(
                    "This is an older draft. Load the latest revision before saving."
                );
            int version = checked((latest?.GetAttributeValue<int>("mlc_version") ?? 0) + 1);
            // The revision key rejects competing attempts to start the next draft.
            revisionId = service.Create(
                new Entity("mlc_revision")
                {
                    ["mlc_name"] = draft.Table + " v" + version,
                    ["mlc_templateid"] = new EntityReference("mlc_template", templateId),
                    ["mlc_version"] = version,
                    ["mlc_status"] = "Draft",
                }
            );
        }
        Guid Row(string table, string key, Action<Entity> fill)
        {
            var row = new Entity(table)
            {
                ["mlc_name"] = key,
                ["mlc_key"] = key,
                ["mlc_revisionid"] = new EntityReference("mlc_revision", revisionId),
            };
            fill(row);
            return service.Create(row);
        }
        int groupIndex = 0,
            conditionIndex = 0;
        string Group(GroupDto group, string? parent)
        {
            if (
                group == null
                || group.Conditions == null
                || group.Groups == null
                || group.Conditions.Length + group.Groups.Length == 0
            )
                throw new InvalidPluginExecutionException(DraftTemplate.GroupRefusal);
            var key = "group_" + ++groupIndex;
            Row(
                "mlc_documentconditiongroup",
                key,
                row =>
                {
                    row["mlc_parentkey"] = parent;
                    row["mlc_all"] = group.All;
                }
            );
            foreach (var condition in group.Conditions)
            {
                condition.ToModel();
                // The lookup record's name and table are read on load, never stored.
                condition.LiteralLabel = null;
                condition.LiteralTable = null;
                Row(
                    "mlc_condition",
                    "condition_" + ++conditionIndex,
                    row =>
                    {
                        row["mlc_groupkey"] = key;
                        row["mlc_payload"] = JsonWire.Write(condition);
                    }
                );
            }
            foreach (var child in group.Groups)
                Group(child, key);
            return key;
        }
        foreach (var source in draft.Sources)
        {
            source.ToModel();
            Row("mlc_source", source.Alias, row => row["mlc_payload"] = JsonWire.Write(source));
        }
        foreach (var section in draft.Destinations)
        {
            Row(
                "mlc_destination",
                section.Key,
                row =>
                {
                    row["mlc_name"] = string.IsNullOrWhiteSpace(section.Name)
                        ? section.Key
                        : section.Name!.Trim();
                    row["mlc_libraryid"] = new EntityReference(
                        "mlc_library",
                        Guid.Parse(section.LibraryId)
                    );
                }
            );
            int order = 0;
            foreach (var folder in section.Folders)
            {
                var group = folder.Condition == null ? null : Group(folder.Condition, null);
                Row(
                    "mlc_folder",
                    folder.Key,
                    row =>
                    {
                        row["mlc_sectionkey"] = section.Key;
                        row["mlc_parentkey"] = folder.Parent;
                        row["mlc_expression"] = folder.Name;
                        row["mlc_groupkey"] = group;
                        row["mlc_order"] = order++;
                    }
                );
            }
        }
        new SnapshotReader(service).ValidateMetadata(new TemplateStore(service).Read(revisionId));
        var saved = service.Retrieve("mlc_revision", revisionId, new ColumnSet("mlc_status"));
        context.OutputParameters["Result"] = JsonWire.Write(
            new DraftResult
            {
                TemplateId = templateId.ToString("D"),
                RevisionId = revisionId.ToString("D"),
                RowVersion = saved.RowVersion,
            }
        );
    }
}
