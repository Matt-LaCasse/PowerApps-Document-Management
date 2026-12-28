using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using MLC.DocumentManagement.Conditions;
using MLC.DocumentManagement.Domain;

namespace MLC.DocumentManagement.Dataverse;

public sealed class TemplateStore
{
    private readonly IOrganizationService service;

    public TemplateStore(IOrganizationService service)
    {
        this.service = service;
    }

    /// <summary>
    /// Loads a revision's normalized rows and validates the assembled template and destination catalog.
    /// </summary>
    /// <param name="revisionId">The Dataverse revision row whose configuration is loaded.</param>
    /// <returns>The validated template with its sources, destinations, and folder tree.</returns>
    public DocumentTemplate Read(Guid revisionId)
    {
        var revision = service.Retrieve(
            "mlc_revision",
            revisionId,
            new ColumnSet("mlc_templateid", "mlc_version")
        );
        var templateRef =
            revision.GetAttributeValue<EntityReference>("mlc_templateid")
            ?? throw new EvaluationBlockedException("Revision has no template.");
        var templateRow = service.Retrieve(
            "mlc_template",
            templateRef.Id,
            new ColumnSet("mlc_table")
        );
        var template = new DocumentTemplate
        {
            Id = templateRow.Id,
            Table = Text(templateRow, "mlc_table"),
            Revision = revision.GetAttributeValue<int>("mlc_version"),
        };
        foreach (var row in Children("mlc_source", revisionId, "mlc_payload"))
            template.Sources.Add(JsonWire.Read<SourceDto>(Text(row, "mlc_payload")).ToModel());
        var folders = Children(
            "mlc_folder",
            revisionId,
            "mlc_key",
            "mlc_sectionkey",
            "mlc_parentkey",
            "mlc_expression",
            "mlc_groupkey",
            "mlc_order"
        );
        var groups = Children(
            "mlc_documentconditiongroup",
            revisionId,
            "mlc_key",
            "mlc_parentkey",
            "mlc_all"
        );
        var conditions = Children("mlc_condition", revisionId, "mlc_groupkey", "mlc_payload");
        var byGroup = groups.ToDictionary(g => Text(g, "mlc_key"), StringComparer.Ordinal);
        var usedGroups = new HashSet<string>(StringComparer.Ordinal);
        Predicate Group(string key, HashSet<string> path)
        {
            if (!path.Add(key) || !byGroup.TryGetValue(key, out var row))
                throw new EvaluationBlockedException("Invalid condition tree.");
            if (!usedGroups.Add(key))
                throw new EvaluationBlockedException(
                    "Condition groups must belong to one folder tree."
                );
            var children = conditions
                .Where(c => Text(c, "mlc_groupkey") == key)
                .Select(c =>
                    (Predicate)JsonWire.Read<ConditionDto>(Text(c, "mlc_payload")).ToModel()
                )
                .ToList();
            foreach (
                var child in groups.Where(g => g.GetAttributeValue<string>("mlc_parentkey") == key)
            )
                children.Add(
                    Group(Text(child, "mlc_key"), new HashSet<string>(path, StringComparer.Ordinal))
                );
            return new ConditionGroup(row.GetAttributeValue<bool>("mlc_all"), children.ToArray());
        }
        var sectionKeys = new HashSet<string>();
        foreach (var row in Children("mlc_destination", revisionId, "mlc_key", "mlc_libraryid"))
        {
            var key = Text(row, "mlc_key");
            if (!sectionKeys.Add(key))
                throw new EvaluationBlockedException("Duplicate destination section key.");
            var libraryRef =
                row.GetAttributeValue<EntityReference>("mlc_libraryid")
                ?? throw new EvaluationBlockedException("Destination has no approved library.");
            var section = Destination(key, libraryRef.Id);
            foreach (var folder in folders.Where(f => Text(f, "mlc_sectionkey") == key))
            {
                var groupKey = folder.GetAttributeValue<string>("mlc_groupkey");
                if (
                    groupKey != null
                    && byGroup.TryGetValue(groupKey, out var rootGroup)
                    && rootGroup.GetAttributeValue<string>("mlc_parentkey") != null
                )
                    throw new EvaluationBlockedException(
                        "Folder must reference a root condition group."
                    );
                section.Nodes.Add(
                    new FolderNode
                    {
                        Key = Text(folder, "mlc_key"),
                        ParentKey = folder.GetAttributeValue<string>("mlc_parentkey"),
                        Name = Text(folder, "mlc_expression"),
                        Order = folder.GetAttributeValue<int>("mlc_order"),
                        Condition =
                            groupKey == null ? null : Group(groupKey, new HashSet<string>()),
                    }
                );
            }
            template.Destinations.Add(section);
        }
        if (
            folders.Any(f => !sectionKeys.Contains(Text(f, "mlc_sectionkey")))
            || usedGroups.Count != groups.Count
            || conditions.Any(c => !usedGroups.Contains(Text(c, "mlc_groupkey")))
        )
            throw new EvaluationBlockedException("Orphaned configuration rows are not permitted.");
        TemplateValidator.Validate(template);
        return template;
    }

    /// <summary>The destination for an approved library, checked against its site.</summary>
    /// <param name="key">The destination's section key.</param>
    /// <param name="libraryId">The mlc_library row the destination files into.</param>
    /// <returns>The destination without its folders.</returns>
    internal DestinationSection Destination(string key, Guid libraryId)
    {
        var library = service.Retrieve(
            "mlc_library",
            libraryId,
            new ColumnSet("mlc_siteid", "mlc_listid", "mlc_entryid", "mlc_entryurl", "mlc_approved")
        );
        var siteRef =
            library.GetAttributeValue<EntityReference>("mlc_siteid")
            ?? throw new EvaluationBlockedException("Library has no site.");
        var site = service.Retrieve(
            "mlc_site",
            siteRef.Id,
            new ColumnSet("mlc_webid", "mlc_url", "mlc_approved")
        );
        var entryUrl = Text(library, "mlc_entryurl");
        var siteUrl = new Uri(Text(site, "mlc_url")).AbsoluteUri.TrimEnd('/');
        if (!entryUrl.StartsWith(siteUrl + "/", StringComparison.OrdinalIgnoreCase))
            throw new EvaluationBlockedException("Library entry is outside approved web.");
        return new DestinationSection
        {
            Key = key,
            Library = new ApprovedLibrary
            {
                ApprovalId = library.Id,
                WebId = Guid.Parse(Text(site, "mlc_webid")),
                ListId = Guid.Parse(Text(library, "mlc_listid")),
                EntryId = Guid.Parse(Text(library, "mlc_entryid")),
                EntryUrl = entryUrl,
                Approved =
                    site.GetAttributeValue<bool>("mlc_approved")
                    && library.GetAttributeValue<bool>("mlc_approved"),
            },
        };
    }

    /// <summary>
    /// Every row of a revision's configuration table. It reads page after page at Dataverse's
    /// largest page size (5,000), so a revision of any size reads completely.
    /// </summary>
    /// <param name="table">The configuration table (mlc_source, mlc_folder, ...).</param>
    /// <param name="revision">The revision whose rows are read.</param>
    /// <param name="columns">The columns to read.</param>
    /// <returns>The rows in primary key order.</returns>
    public IReadOnlyList<Entity> Children(string table, Guid revision, params string[] columns)
    {
        var rows = new List<Entity>();
        var query = new QueryExpression(table)
        {
            ColumnSet = new ColumnSet(columns),
            PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 },
        };
        query.Criteria.AddCondition("mlc_revisionid", ConditionOperator.Equal, revision);
        query.AddOrder(table + "id", OrderType.Ascending);
        while (true)
        {
            var page = service.RetrieveMultiple(query);
            rows.AddRange(page.Entities);
            if (!page.MoreRecords)
                return rows;
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    internal static string Text(Entity entity, string column) =>
        entity.GetAttributeValue<string>(column)
        ?? throw new EvaluationBlockedException("Required configuration value missing: " + column);
}
