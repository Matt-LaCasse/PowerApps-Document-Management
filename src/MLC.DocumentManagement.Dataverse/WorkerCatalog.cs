using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using MLC.DocumentManagement.Conditions;

namespace MLC.DocumentManagement.Dataverse;

public sealed class WorkerLibrary
{
    public Guid Id { get; set; }
    public SharePointTarget Target { get; set; } = null!;
    public Guid EntryId { get; set; }
    public Guid NativeParentId { get; set; }
    public Guid NativeSiteId { get; set; }
    public string EntryUrl { get; set; } = "";
}

public sealed class WorkerCatalog
{
    private readonly IOrganizationService service;

    public WorkerCatalog(IOrganizationService service)
    {
        this.service = service;
    }

    /// <summary>
    /// Reads where folder work for a library is written. The only access gate is that the site
    /// and library are approved (not suspended); folders inherit the library's permissions, so
    /// the library's policy-update state and ACL are not consulted.
    /// </summary>
    /// <param name="id">The approved library row.</param>
    /// <param name="requireApproved">
    /// False only for a write already sent to SharePoint, which may finish and record its result
    /// after the site or library is suspended. Nothing new starts without approval.
    /// </param>
    /// <returns>The library's SharePoint target and native identities.</returns>
    /// <summary>
    /// Whether a library was removed from Documents (or no longer exists). Its unsent folder work
    /// is cancelled and it is not planned.
    /// </summary>
    public bool Removed(Guid id)
    {
        var query = new QueryExpression("mlc_library")
        {
            ColumnSet = new ColumnSet("statecode"),
            TopCount = 1,
        };
        query.Criteria.AddCondition("mlc_libraryid", ConditionOperator.Equal, id);
        var row = service.RetrieveMultiple(query).Entities.FirstOrDefault();
        return row == null || CatalogAdministration.IsRemoved(row);
    }

    public WorkerLibrary Read(Guid id, bool requireApproved = true)
    {
        var row = service.Retrieve(
            "mlc_library",
            id,
            new ColumnSet(
                "mlc_siteid",
                "mlc_listid",
                "mlc_entryid",
                "mlc_entryurl",
                "mlc_nativeparentid",
                "mlc_approved"
            )
        );
        var siteRef =
            row.GetAttributeValue<EntityReference>("mlc_siteid")
            ?? throw new EvaluationBlockedException("Library site approval missing.");
        var site = service.Retrieve(
            "mlc_site",
            siteRef.Id,
            new ColumnSet("mlc_nativeid", "mlc_webid", "mlc_url", "mlc_approved")
        );
        if (
            requireApproved
            && (
                !row.GetAttributeValue<bool>("mlc_approved")
                || !site.GetAttributeValue<bool>("mlc_approved")
            )
        )
            throw new EvaluationBlockedException("Site or library is suspended.");
        var entry = new Uri(TemplateStore.Text(row, "mlc_entryurl"));
        var target = new SharePointTarget(
            TemplateStore.Text(site, "mlc_url"),
            Guid.Parse(TemplateStore.Text(site, "mlc_webid")),
            Guid.Parse(TemplateStore.Text(row, "mlc_listid")),
            Uri.UnescapeDataString(entry.AbsolutePath)
        );
        if (
            entry.GetLeftPart(UriPartial.Authority) != target.Web.GetLeftPart(UriPartial.Authority)
            || entry.Query.Length != 0
            || entry.Fragment.Length != 0
        )
            throw new EvaluationBlockedException("Entry URL is outside the approved origin.");
        var result = new WorkerLibrary
        {
            Id = id,
            Target = target,
            EntryId = Guid.Parse(TemplateStore.Text(row, "mlc_entryid")),
            EntryUrl = entry.AbsoluteUri,
            NativeParentId =
                row.GetAttributeValue<EntityReference>("mlc_nativeparentid")?.Id ?? Guid.Empty,
            NativeSiteId =
                site.GetAttributeValue<EntityReference>("mlc_nativeid")?.Id ?? Guid.Empty,
        };
        if (
            result.EntryId == Guid.Empty
            || result.NativeParentId == Guid.Empty
            || result.NativeSiteId == Guid.Empty
        )
            throw new EvaluationBlockedException(
                "Approved physical/native identities are incomplete."
            );
        return result;
    }
}
