using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace ClockyPlugin
{
    public class ReviseWorkPlanPlugin : IPlugin
    {
        // source marker column - create it before import
        public const string WorkPlanTable = "imd_workplan";
        public const string WorkPlanVersionField = "imd_workplanversion";
        public const string UserProjectTable = "imd_userproject";
        public const string UserProjectWorkPlanField = "imd_workplan";
        public const string AllocationTable = "imd_allocation";
        public const string AllocationUserProjectField = "imd_userproject";
        public const string ParentWorkPlanField = "imd_parentworkplan";
        public const string UserProjectSourceField = "imd_sourceuserproject";

        public int MaxSyncCopyRecords { get; set; } = 1100;
        // largest revision seen is 1,036 records, so the limit sits just above it

        public void Execute(IServiceProvider serviceProvider)
        {
            var context = (IPluginExecutionContext)serviceProvider.GetService(typeof(IPluginExecutionContext));
            var serviceFactory = (IOrganizationServiceFactory)serviceProvider.GetService(typeof(IOrganizationServiceFactory));
            var service = serviceFactory.CreateOrganizationService(null);
            var tracing = (ITracingService)serviceProvider.GetService(typeof(ITracingService));

            if (!context.InputParameters.Contains("WorkPlanId")
                || !(context.InputParameters["WorkPlanId"] is EntityReference workPlanRef))
                throw new InvalidPluginExecutionException("imd_ReviseWorkPlan requires WorkPlanId.");

            DateTime? newStart = context.InputParameters.Contains("NewStartDate")
                ? (DateTime?)context.InputParameters["NewStartDate"] : null;
            DateTime? newEnd = context.InputParameters.Contains("NewEndDate")
                ? (DateTime?)context.InputParameters["NewEndDate"] : null;

            var oldPlan = service.Retrieve(WorkPlanTable, workPlanRef.Id,
                new ColumnSet(WorkPlanVersionField, "statecode"));
            if (oldPlan.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                throw new InvalidPluginExecutionException("Only an active work plan can be revised.");

            decimal oldVersion = oldPlan.GetAttributeValue<decimal>(WorkPlanVersionField);
            decimal newVersion = oldVersion + 0.1m;

            var userProjects = GetActiveUserProjects(service, workPlanRef.Id);
            int allocationCount = 0;
            var allocationsByProject = new Dictionary<Guid, List<Entity>>();
            foreach (var up in userProjects)
            {
                var allocs = GetActiveAllocations(service, up.Id);
                allocationsByProject[up.Id] = allocs;
                allocationCount += allocs.Count;
            }
            int estimatedCreates = userProjects.Count + allocationCount;
            tracing.Trace($"[Revise] Plan {workPlanRef.Id} v{oldVersion} -> v{newVersion}: " +
                $"{userProjects.Count} user projects, {allocationCount} allocations, " +
                $"estimated creates {estimatedCreates}, sync limit {MaxSyncCopyRecords}.");

            var newPlan = new Entity(WorkPlanTable)
            {
                [WorkPlanVersionField] = newVersion,
                [ParentWorkPlanField] = new EntityReference(WorkPlanTable, workPlanRef.Id)
            };
            if (newStart.HasValue) newPlan["imd_startdate"] = newStart.Value;
            if (newEnd.HasValue) newPlan["imd_enddate"] = newEnd.Value;
            Guid newPlanId = service.Create(newPlan);

            int copiedUserProjects = 0;
            int copiedAllocations = 0;
            string copyMode;

            if (estimatedCreates <= MaxSyncCopyRecords)
            {
                // copy inside one transaction - any failure rolls everything back
                copyMode = "Synchronous";
                foreach (var up in userProjects)
                {
                    Guid copiedUpId = CopyUserProject(service, up, newPlanId);
                    copiedUserProjects++;
                    foreach (var alloc in allocationsByProject[up.Id])
                    {
                        CopyAllocation(service, alloc, copiedUpId);
                        copiedAllocations++;
                    }
                }
                DeactivatePlanAndProjects(service, workPlanRef.Id, userProjects);
            }
            else
            {
                // over the limit, leave the old plan active for the async worker
                copyMode = "Queued";
                tracing.Trace($"[Revise] Copy queued: {estimatedCreates} records exceed " +
                    $"the sync limit of {MaxSyncCopyRecords}. Draft {newPlanId} created; " +
                    "old plan left active until the chunked copy completes.");
            }

            context.OutputParameters["NewWorkPlanId"] = new EntityReference(WorkPlanTable, newPlanId);
            context.OutputParameters["NewVersion"] = newVersion;
            context.OutputParameters["CopyMode"] = copyMode;
            context.OutputParameters["CopiedUserProjects"] = copiedUserProjects;
            context.OutputParameters["CopiedAllocations"] = copiedAllocations;
        }

        private List<Entity> GetActiveUserProjects(IOrganizationService service, Guid workPlanId)
        {
            var q = new QueryExpression(UserProjectTable)
            {
                ColumnSet = new ColumnSet(true)
            };
            q.Criteria.AddCondition(UserProjectWorkPlanField, ConditionOperator.Equal, workPlanId);
            q.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            return service.RetrieveMultiple(q).Entities.ToList();
        }

        private List<Entity> GetActiveAllocations(IOrganizationService service, Guid userProjectId)
        {
            var q = new QueryExpression(AllocationTable)
            {
                ColumnSet = new ColumnSet(true)
            };
            q.Criteria.AddCondition(AllocationUserProjectField, ConditionOperator.Equal, userProjectId);
            q.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            return service.RetrieveMultiple(q).Entities.ToList();
        }

        private static readonly HashSet<string> SystemAttributes = new HashSet<string>
        {
            "createdon", "createdby", "modifiedon", "modifiedby",
            "versionnumber", "importsequencenumber", "overriddencreatedon",
            "timezoneruleversionnumber", "utcconversiontimezonecode"
        };

        private Guid CopyUserProject(IOrganizationService service, Entity source, Guid newPlanId)
        {
            var copy = new Entity(UserProjectTable);
            foreach (var attr in source.Attributes)
            {
                if (attr.Key == UserProjectTable + "id" || attr.Key == "statecode"
                    || attr.Key == "statuscode" || attr.Key == UserProjectWorkPlanField
                    || SystemAttributes.Contains(attr.Key))
                    continue;
                copy[attr.Key] = attr.Value;
            }
            copy[UserProjectWorkPlanField] = new EntityReference(WorkPlanTable, newPlanId);
            copy[UserProjectSourceField] = new EntityReference(UserProjectTable, source.Id);
            return service.Create(copy);
        }

        private Guid CopyAllocation(IOrganizationService service, Entity source, Guid newUserProjectId)
        {
            var copy = new Entity(AllocationTable);
            foreach (var attr in source.Attributes)
            {
                if (attr.Key == AllocationTable + "id" || attr.Key == "statecode"
                    || attr.Key == "statuscode" || attr.Key == AllocationUserProjectField
                    || SystemAttributes.Contains(attr.Key))
                    continue;
                copy[attr.Key] = attr.Value;
            }
            copy[AllocationUserProjectField] = new EntityReference(UserProjectTable, newUserProjectId);
            return service.Create(copy);
        }

        // deactivate only the records this revision copied
        private void DeactivatePlanAndProjects(IOrganizationService service, Guid oldPlanId, List<Entity> userProjects)
        {
            foreach (var up in userProjects)
            {
                var deact = new Entity(UserProjectTable, up.Id) { ["statecode"] = new OptionSetValue(1) };
                service.Update(deact);
            }
            var deactPlan = new Entity(WorkPlanTable, oldPlanId) { ["statecode"] = new OptionSetValue(1) };
            service.Update(deactPlan);
        }
    }
}
