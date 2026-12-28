using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using MLC.DocumentManagement.Conditions;

namespace MLC.DocumentManagement.Dataverse;

public static class TemplateLifecycle
{
    public static ColumnSet Columns() =>
        new ColumnSet(
            "mlc_table",
            "mlc_publishedrevisionid",
            "mlc_disabled",
            "mlc_startsutc",
            "mlc_endsutc"
        );

    public static Entity? Find(IOrganizationService service, Guid id)
    {
        var query = new QueryExpression("mlc_template") { ColumnSet = Columns(), TopCount = 2 };
        query.Criteria.AddCondition("mlc_templateid", ConditionOperator.Equal, id);
        return service.RetrieveMultiple(query).Entities.SingleOrDefault();
    }

    public static bool Active(Entity? row, DateTime utc)
    {
        if (row == null || row.GetAttributeValue<bool>("mlc_disabled"))
            return false;
        var start = row.GetAttributeValue<DateTime?>("mlc_startsutc");
        var end = row.GetAttributeValue<DateTime?>("mlc_endsutc");
        return (!start.HasValue || start.Value <= utc) && (!end.HasValue || utc < end.Value);
    }

    public static void Validate(Entity target, Entity? existing)
    {
        DateTime? Read(string key) =>
            target.Contains(key)
                ? target.GetAttributeValue<DateTime?>(key)
                : existing?.GetAttributeValue<DateTime?>(key);
        var start = Read("mlc_startsutc");
        var end = Read("mlc_endsutc");
        if (start.HasValue && end.HasValue && end <= start)
            throw new EvaluationBlockedException("End date must be after start date.");
    }
}
