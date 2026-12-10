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
    public class ClockyPluginTests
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

        [Fact]
        public void ClockIn_CreatesOneEntry_WithCorrectStatusAndType()
        {
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();

            var userId = Guid.NewGuid();
            var locationId = Guid.NewGuid();

            var location = new Entity("new_location", locationId)
            {
                ["new_name"] = "Chicago"
            };

            var clockInTime = new DateTime(2026, 11, 20, 8, 5, 0, DateTimeKind.Local);

            var user = new Entity("systemuser", userId)
            {
                ["imd_officestatus"] = new OptionSetValue(1),
                ["new_location"] = new EntityReference("new_location", locationId),
                ["new_clockentrytime"] = clockInTime,
                ["new_clockinfrom"] = new OptionSetValue(100000001),
                ["new_clockinapp"] = new OptionSetValue(100000000)
            };

            context.Initialize(new List<Entity> { location, user });

            var target = new Entity("systemuser", userId);

            var pluginContext = IXrmBaseContextPluginExtensions.GetDefaultPluginContext(context);
            pluginContext.MessageName = "Update";
            pluginContext.Stage = 40;
            pluginContext.PrimaryEntityName = "systemuser";
            pluginContext.InputParameters = new ParameterCollection
            {
                { "Target", target }
            };

            IXrmBaseContextPluginExtensions.ExecutePluginWith<Create_Clock_entries>(context, pluginContext);

            var query = new QueryExpression("imd_clockentry")
            {
                ColumnSet = new ColumnSet(true)
            };
            var entries = service.RetrieveMultiple(query).Entities;

            Assert.Single(entries);
            var entry = entries.First();

            Assert.Equal(userId, ((EntityReference)entry["imd_employee"]).Id);
            Assert.Equal(clockInTime, (DateTime)entry["imd_clockin"]);
            Assert.Equal(2, ((OptionSetValue)entry["new_clockinstatus"]).Value);
            Assert.Equal(100000000, ((OptionSetValue)entry["new_entrytype"]).Value);
        }

        [Fact]
        public void ClockOut_ClosesLatestOpenEntry_WithDuration()
        {
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();

            var userId = Guid.NewGuid();
            var locationId = Guid.NewGuid();

            var location = new Entity("new_location", locationId)
            {
                ["new_name"] = "Chicago"
            };

            var clockInTime = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Local);
            var clockOutTime = new DateTime(2026, 11, 20, 17, 0, 0, DateTimeKind.Local);

            var user = new Entity("systemuser", userId)
            {
                ["imd_officestatus"] = new OptionSetValue(2),
                ["new_location"] = new EntityReference("new_location", locationId),
                ["new_clockentrytime"] = clockOutTime,
                ["new_clockycomments"] = "Day completed successfully."
            };

            var openEntryId = Guid.NewGuid();
            var openEntry = new Entity("imd_clockentry", openEntryId)
            {
                ["imd_employee"] = new EntityReference("systemuser", userId),
                ["imd_clockin"] = clockInTime,
                ["imd_clockout"] = null,
                ["createdon"] = clockInTime
            };

            context.Initialize(new List<Entity> { location, user, openEntry });

            var target = new Entity("systemuser", userId);

            var pluginContext = IXrmBaseContextPluginExtensions.GetDefaultPluginContext(context);
            pluginContext.MessageName = "Update";
            pluginContext.Stage = 40;
            pluginContext.PrimaryEntityName = "systemuser";
            pluginContext.InputParameters = new ParameterCollection
            {
                { "Target", target }
            };

            IXrmBaseContextPluginExtensions.ExecutePluginWith<Create_Clock_entries>(context, pluginContext);

            var updatedEntry = service.Retrieve("imd_clockentry", openEntryId, new ColumnSet(true));

            Assert.NotNull(updatedEntry["imd_clockout"]);
            Assert.Equal(clockOutTime, (DateTime)updatedEntry["imd_clockout"]);
            Assert.Equal("9", updatedEntry["new_durationstring"].ToString());
            Assert.Equal(2, ((OptionSetValue)updatedEntry["new_clockoutstatus"]).Value);
            // the plugin copies the clock-out comment onto the entry
            Assert.Equal("Day completed successfully.", updatedEntry["new_usercomments"].ToString());
        }

        [Fact]
        public void ClockOut_WithNoOpenEntry_DoesNothing()
        {
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();

            var userId = Guid.NewGuid();
            var locationId = Guid.NewGuid();

            var location = new Entity("new_location", locationId)
            {
                ["new_name"] = "Chicago"
            };

            var clockOutTime = new DateTime(2026, 11, 20, 17, 0, 0, DateTimeKind.Local);

            var user = new Entity("systemuser", userId)
            {
                ["imd_officestatus"] = new OptionSetValue(2),
                ["new_location"] = new EntityReference("new_location", locationId),
                ["new_clockentrytime"] = clockOutTime
            };

            context.Initialize(new List<Entity> { location, user });

            var target = new Entity("systemuser", userId);

            var pluginContext = IXrmBaseContextPluginExtensions.GetDefaultPluginContext(context);
            pluginContext.MessageName = "Update";
            pluginContext.Stage = 40;
            pluginContext.PrimaryEntityName = "systemuser";
            pluginContext.InputParameters = new ParameterCollection
            {
                { "Target", target }
            };

            IXrmBaseContextPluginExtensions.ExecutePluginWith<Create_Clock_entries>(context, pluginContext);

            var entries = service.RetrieveMultiple(new QueryExpression("imd_clockentry") { ColumnSet = new ColumnSet(true) }).Entities;
            Assert.Empty(entries);
        }
    }
}
