using System;
using System.Collections.Generic;
using System.Linq;
using FakeXrmEasy.Abstractions;
using FakeXrmEasy.Abstractions.Enums;
using FakeXrmEasy.Middleware;
using FakeXrmEasy.Middleware.Crud;
using FakeXrmEasy.Middleware.Messages;
using FakeXrmEasy.Plugins;
using FakeXrmEasy.Plugins.PluginExecutionContext;
using ClockyPlugin;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace ClockyPluginTests
{
    public class GuardAndReviseTests
    {
        private IXrmFakedContext CreateFakedContext()
        {
            return MiddlewareBuilder.New()
                .SetLicense(FakeXrmEasyLicense.NonCommercial)
                .AddCrud()
                .AddFakeMessageExecutors()
                .UseCrud()
                .UseMessages()
                .Build();
        }

        private Entity ChicagoLocation(Guid locationId) => new Entity("new_location", locationId)
        {
            ["new_name"] = "Chicago"
        };

        private Entity ClockInUser(Guid userId, Guid locationId, DateTime clockInTime) =>
            new Entity("systemuser", userId)
            {
                ["imd_officestatus"] = new OptionSetValue(1),
                ["new_location"] = new EntityReference("new_location", locationId),
                ["new_clockentrytime"] = clockInTime,
                ["new_clockinfrom"] = new OptionSetValue(100000001),
                ["new_clockinapp"] = new OptionSetValue(100000000)
            };

        private Entity ClockOutUser(Guid userId, Guid locationId, DateTime clockOutTime) =>
            new Entity("systemuser", userId)
            {
                ["imd_officestatus"] = new OptionSetValue(2),
                ["new_location"] = new EntityReference("new_location", locationId),
                ["new_clockentrytime"] = clockOutTime
            };

        private void RunClockyPlugin(IXrmFakedContext context, Guid userId)
        {
            var pluginContext = IXrmBaseContextPluginExtensions.GetDefaultPluginContext(context);
            pluginContext.MessageName = "Update";
            pluginContext.Stage = 40;
            pluginContext.PrimaryEntityName = "systemuser";
            pluginContext.InputParameters = new ParameterCollection
            {
                { "Target", new Entity("systemuser", userId) }
            };
            IXrmBaseContextPluginExtensions.ExecutePluginWith<Create_Clock_entries>(context, pluginContext);
        }


        // duplicate guard
        [Fact]
        public void SecondClockIn_WithOpenEntry_ThrowsAndCreatesNothing()
        {
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();
            var userId = Guid.NewGuid();
            var locationId = Guid.NewGuid();
            var clockInTime = new DateTime(2026, 11, 20, 8, 5, 0, DateTimeKind.Local);

            var openEntry = new Entity("imd_clockentry", Guid.NewGuid())
            {
                ["imd_employee"] = new EntityReference("systemuser", userId),
                ["imd_clockin"] = clockInTime,
                ["imd_clockout"] = null,
                ["imd_opensessionkey"] = userId.ToString(),
                ["createdon"] = clockInTime
            };
            context.Initialize(new List<Entity>
                { ChicagoLocation(locationId), ClockInUser(userId, locationId, clockInTime), openEntry });

            var ex = Assert.Throws<InvalidPluginExecutionException>(() => RunClockyPlugin(context, userId));
            Assert.Contains("already has an open clock entry", ex.Message);

            var entries = service.RetrieveMultiple(
                new QueryExpression("imd_clockentry") { ColumnSet = new ColumnSet(true) }).Entities;
            Assert.Single(entries);
        }

        [Fact]
        public void ClockIn_WithNoOpenEntry_SetsOpenSessionKey()
        {
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();
            var userId = Guid.NewGuid();
            var locationId = Guid.NewGuid();
            var clockInTime = new DateTime(2026, 11, 20, 8, 5, 0, DateTimeKind.Local);
            context.Initialize(new List<Entity>
                { ChicagoLocation(locationId), ClockInUser(userId, locationId, clockInTime) });

            RunClockyPlugin(context, userId);

            var entries = service.RetrieveMultiple(
                new QueryExpression("imd_clockentry") { ColumnSet = new ColumnSet(true) }).Entities;
            Assert.Single(entries);
            Assert.Equal(userId.ToString(), entries.First().GetAttributeValue<string>("imd_opensessionkey"));
        }

        [Fact]
        public void ClockOut_ClearsOpenSessionKey()
        {
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();
            var userId = Guid.NewGuid();
            var locationId = Guid.NewGuid();
            var clockInTime = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Local);
            var clockOutTime = new DateTime(2026, 11, 20, 17, 0, 0, DateTimeKind.Local);

            var openEntryId = Guid.NewGuid();
            var openEntry = new Entity("imd_clockentry", openEntryId)
            {
                ["imd_employee"] = new EntityReference("systemuser", userId),
                ["imd_clockin"] = clockInTime,
                ["imd_clockout"] = null,
                ["imd_opensessionkey"] = userId.ToString(),
                ["createdon"] = clockInTime
            };
            context.Initialize(new List<Entity>
                { ChicagoLocation(locationId), ClockOutUser(userId, locationId, clockOutTime), openEntry });

            RunClockyPlugin(context, userId);

            var updated = service.Retrieve("imd_clockentry", openEntryId, new ColumnSet(true));
            Assert.Equal(clockOutTime, (DateTime)updated["imd_clockout"]);
            Assert.Null(updated.GetAttributeValue<string>("imd_opensessionkey"));
        }


        // revise work plan
        private Entity WorkPlan(Guid id, decimal version, int statecode) =>
            new Entity(ReviseWorkPlanPlugin.WorkPlanTable, id)
            {
                [ReviseWorkPlanPlugin.WorkPlanVersionField] = version,
                ["statecode"] = new OptionSetValue(statecode)
            };

        private Entity UserProject(Guid id, Guid workPlanId) =>
            new Entity(ReviseWorkPlanPlugin.UserProjectTable, id)
            {
                [ReviseWorkPlanPlugin.UserProjectWorkPlanField] =
                    new EntityReference(ReviseWorkPlanPlugin.WorkPlanTable, workPlanId),
                ["statecode"] = new OptionSetValue(0),
                ["imd_name"] = "UP-" + id.ToString("N").Substring(0, 8)
                // test-only stand-in column, the copy loop carries the rest the same way
            };

        private Entity Allocation(Guid id, Guid userProjectId) =>
            new Entity(ReviseWorkPlanPlugin.AllocationTable, id)
            {
                [ReviseWorkPlanPlugin.AllocationUserProjectField] =
                    new EntityReference(ReviseWorkPlanPlugin.UserProjectTable, userProjectId),
                ["statecode"] = new OptionSetValue(0),
                ["imd_name"] = "AL-" + id.ToString("N").Substring(0, 8)
            };

        private IPluginExecutionContext RunRevisePlugin(
            IXrmFakedContext context, Guid workPlanId, DateTime? start = null, DateTime? end = null)
        {
            var pluginContext = IXrmBaseContextPluginExtensions.GetDefaultPluginContext(context);
            pluginContext.MessageName = "imd_ReviseWorkPlan";
            pluginContext.Stage = 30;
            pluginContext.PrimaryEntityName = ReviseWorkPlanPlugin.WorkPlanTable;
            var inputs = new ParameterCollection
            {
                { "WorkPlanId", new EntityReference(ReviseWorkPlanPlugin.WorkPlanTable, workPlanId) }
            };
            if (start.HasValue) inputs.Add("NewStartDate", start.Value);
            if (end.HasValue) inputs.Add("NewEndDate", end.Value);
            pluginContext.InputParameters = inputs;
            IXrmBaseContextPluginExtensions.ExecutePluginWith<ReviseWorkPlanPlugin>(context, pluginContext);
            return pluginContext;
        }

        private List<Entity> AllOf(IOrganizationService service, string entityName) =>
            service.RetrieveMultiple(
                new QueryExpression(entityName) { ColumnSet = new ColumnSet(true) }).Entities.ToList();

        [Fact]
        public void SmallRevision_CopiesSynchronouslyAndDeactivatesOldPlan()
        {
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();
            var oldPlanId = Guid.NewGuid();
            var up1 = Guid.NewGuid();
            var up2 = Guid.NewGuid();
            var entities = new List<Entity>
            {
                WorkPlan(oldPlanId, 1.1m, 0),
                UserProject(up1, oldPlanId),
                UserProject(up2, oldPlanId),
                Allocation(Guid.NewGuid(), up1),
                Allocation(Guid.NewGuid(), up1),
                Allocation(Guid.NewGuid(), up2),
                Allocation(Guid.NewGuid(), up2)
            };
            context.Initialize(entities);

            var pluginContext = RunRevisePlugin(context, oldPlanId,
                new DateTime(2027, 1, 1), new DateTime(2027, 12, 31));

            Assert.Equal("Synchronous", pluginContext.OutputParameters["CopyMode"].ToString());
            Assert.Equal(1.2m, (decimal)pluginContext.OutputParameters["NewVersion"]);
            Assert.Equal(2, (int)pluginContext.OutputParameters["CopiedUserProjects"]);
            Assert.Equal(4, (int)pluginContext.OutputParameters["CopiedAllocations"]);

            var newPlanId = ((EntityReference)pluginContext.OutputParameters["NewWorkPlanId"]).Id;
            var newPlan = service.Retrieve(ReviseWorkPlanPlugin.WorkPlanTable, newPlanId, new ColumnSet(true));
            Assert.Equal(1.2m, newPlan.GetAttributeValue<decimal>(ReviseWorkPlanPlugin.WorkPlanVersionField));
            Assert.Equal(oldPlanId,
                ((EntityReference)newPlan[ReviseWorkPlanPlugin.ParentWorkPlanField]).Id);

            var copiedUps = AllOf(service, ReviseWorkPlanPlugin.UserProjectTable)
                .Where(e => e.Id != up1 && e.Id != up2).ToList();
            Assert.Equal(2, copiedUps.Count);
            foreach (var copy in copiedUps)
            {
                Assert.Equal(newPlanId,
                    ((EntityReference)copy[ReviseWorkPlanPlugin.UserProjectWorkPlanField]).Id);
                Assert.NotNull(copy[ReviseWorkPlanPlugin.UserProjectSourceField]);
            }

            var copiedAllocs = AllOf(service, ReviseWorkPlanPlugin.AllocationTable)
                .Where(e => ((EntityReference)e[ReviseWorkPlanPlugin.AllocationUserProjectField]).Id != up1
                         && ((EntityReference)e[ReviseWorkPlanPlugin.AllocationUserProjectField]).Id != up2)
                .ToList();
            Assert.Equal(4, copiedAllocs.Count);

            var oldPlan = service.Retrieve(ReviseWorkPlanPlugin.WorkPlanTable, oldPlanId, new ColumnSet("statecode"));
            Assert.Equal(1, oldPlan.GetAttributeValue<OptionSetValue>("statecode").Value);
            foreach (var upId in new[] { up1, up2 })
            {
                var up = service.Retrieve(ReviseWorkPlanPlugin.UserProjectTable, upId, new ColumnSet("statecode"));
                Assert.Equal(1, up.GetAttributeValue<OptionSetValue>("statecode").Value);
            }
        }

        [Fact]
        public void OverLimitRevision_ReturnsQueuedAndLeavesOldPlanActive()
        {
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();
            var oldPlanId = Guid.NewGuid();
            var entities = new List<Entity> { WorkPlan(oldPlanId, 1.1m, 0) };
            for (int i = 0; i < 1101; i++)
                entities.Add(UserProject(Guid.NewGuid(), oldPlanId));
            context.Initialize(entities);

            var pluginContext = RunRevisePlugin(context, oldPlanId);

            Assert.Equal("Queued", pluginContext.OutputParameters["CopyMode"].ToString());
            Assert.Equal(0, (int)pluginContext.OutputParameters["CopiedUserProjects"]);
            Assert.Equal(0, (int)pluginContext.OutputParameters["CopiedAllocations"]);

            var newPlanId = ((EntityReference)pluginContext.OutputParameters["NewWorkPlanId"]).Id;
            var newPlan = service.Retrieve(ReviseWorkPlanPlugin.WorkPlanTable, newPlanId, new ColumnSet(true));
            Assert.Equal(1.2m, newPlan.GetAttributeValue<decimal>(ReviseWorkPlanPlugin.WorkPlanVersionField));

            Assert.Equal(2, AllOf(service, ReviseWorkPlanPlugin.WorkPlanTable).Count);
            var oldPlan = service.Retrieve(ReviseWorkPlanPlugin.WorkPlanTable, oldPlanId, new ColumnSet("statecode"));
            Assert.Equal(0, oldPlan.GetAttributeValue<OptionSetValue>("statecode").Value);
            Assert.Equal(1101, AllOf(service, ReviseWorkPlanPlugin.UserProjectTable).Count);
        }

        [Fact]
        public void ReviseInactivePlan_Throws()
        {
            var context = CreateFakedContext();
            var oldPlanId = Guid.NewGuid();
            context.Initialize(new List<Entity> { WorkPlan(oldPlanId, 1.1m, 1) });

            var ex = Assert.Throws<InvalidPluginExecutionException>(
                () => RunRevisePlugin(context, oldPlanId));
            Assert.Contains("Only an active work plan can be revised", ex.Message);
        }
    }
}
