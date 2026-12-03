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
        /// <summary>
        /// Factory helper to instantiate a FakeXrmEasy context with required CRUD and message executors.
        /// </summary>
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

        /// <summary>
        /// Test 1: Clock-in creates exactly one imd_clockentry record with correct status and entry type.
        /// </summary>
        [Fact]
        public void ClockIn_CreatesOneEntry_WithCorrectStatusAndType()
        {
            // Arrange
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();

            var userId = Guid.NewGuid();
            var locationId = Guid.NewGuid();

            var location = new Entity("new_location", locationId)
            {
                ["new_name"] = "Chicago"
            };

            // 8:05 AM in Chicago location falls within On-Time window (8:00 AM - 8:11 AM -> status = 2)
            var clockInTime = new DateTime(2026, 11, 20, 8, 5, 0, DateTimeKind.Local);

            var user = new Entity("systemuser", userId)
            {
                ["imd_officestatus"] = new OptionSetValue(1), // OfficeStatus: 1 = Clock-in
                ["new_location"] = new EntityReference("new_location", locationId),
                ["new_clockentrytime"] = clockInTime,
                ["new_clockinfrom"] = new OptionSetValue(100000001), // From Remote (triggers entrytype 100000000)
                ["new_clockinapp"] = new OptionSetValue(100000000)   // Canvas App / PowerApps
            };

            context.Initialize(new List<Entity> { location, user });

            var target = new Entity("systemuser", userId);

            var pluginContext = IXrmBaseContextPluginExtensions.GetDefaultPluginContext(context);
            pluginContext.MessageName = "Update";
            pluginContext.Stage = 40; // Post-operation
            pluginContext.PrimaryEntityName = "systemuser";
            pluginContext.InputParameters = new ParameterCollection
            {
                { "Target", target }
            };

            // Act
            IXrmBaseContextPluginExtensions.ExecutePluginWith<Create_Clock_entries>(context, pluginContext);

            // Assert
            var query = new QueryExpression("imd_clockentry")
            {
                ColumnSet = new ColumnSet(true)
            };
            var entries = service.RetrieveMultiple(query).Entities;

            Assert.Single(entries);
            var entry = entries.First();

            Assert.Equal(userId, ((EntityReference)entry["imd_employee"]).Id);
            Assert.Equal(clockInTime, (DateTime)entry["imd_clockin"]);
            Assert.Equal(2, ((OptionSetValue)entry["new_clockinstatus"]).Value); // On-Time (status = 2)
            Assert.Equal(100000000, ((OptionSetValue)entry["new_entrytype"]).Value);
        }

        /// <summary>
        /// Test 2: Clock-out finds the latest open imd_clockentry record and closes it with calculated duration and status.
        /// </summary>
        [Fact]
        public void ClockOut_ClosesLatestOpenEntry_WithDuration()
        {
            // Arrange
            var context = CreateFakedContext();
            var service = context.GetOrganizationService();

            var userId = Guid.NewGuid();
            var locationId = Guid.NewGuid();

            var location = new Entity("new_location", locationId)
            {
                ["new_name"] = "Chicago"
            };

            var clockInTime = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Local);
            var clockOutTime = new DateTime(2026, 11, 20, 17, 0, 0, DateTimeKind.Local); // Exactly 9.0 hours later -> On-Time

            var user = new Entity("systemuser", userId)
            {
                ["imd_officestatus"] = new OptionSetValue(2), // OfficeStatus: 2 = Clock-out
                ["new_location"] = new EntityReference("new_location", locationId),
                ["new_clockentrytime"] = clockOutTime,
                ["new_clockycomments"] = "Day completed successfully."
            };

            // Existing open clock entry in Dataverse (imd_clockout is null)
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
            pluginContext.Stage = 40; // Post-operation
            pluginContext.PrimaryEntityName = "systemuser";
            pluginContext.InputParameters = new ParameterCollection
            {
                { "Target", target }
            };

            // Act
            IXrmBaseContextPluginExtensions.ExecutePluginWith<Create_Clock_entries>(context, pluginContext);

            // Assert
            var updatedEntry = service.Retrieve("imd_clockentry", openEntryId, new ColumnSet(true));

            Assert.NotNull(updatedEntry["imd_clockout"]);
            Assert.Equal(clockOutTime, (DateTime)updatedEntry["imd_clockout"]);
            Assert.Equal("9", updatedEntry["new_durationstring"].ToString()); // 9.00 hours
            Assert.Equal(2, ((OptionSetValue)updatedEntry["new_clockoutstatus"]).Value); // On-Time (17:00 - 17:10)
            Assert.Equal("Day completed successfully.", updatedEntry["new_usercomments"]?.ToString());
        }

        /// <summary>
        /// Test 3: Clock-out when no open entry exists completes cleanly and makes no changes.
        /// </summary>
        [Fact]
        public void ClockOut_WithNoOpenEntry_DoesNothing()
        {
            // Arrange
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
                ["imd_officestatus"] = new OptionSetValue(2), // Clock-out
                ["new_location"] = new EntityReference("new_location", locationId),
                ["new_clockentrytime"] = clockOutTime
            };

            // No open imd_clockentry records exist in database
            context.Initialize(new List<Entity> { location, user });

            var target = new Entity("systemuser", userId);

            var pluginContext = IXrmBaseContextPluginExtensions.GetDefaultPluginContext(context);
            pluginContext.MessageName = "Update";
            pluginContext.Stage = 40; // Post-operation
            pluginContext.PrimaryEntityName = "systemuser";
            pluginContext.InputParameters = new ParameterCollection
            {
                { "Target", target }
            };

            // Act
            IXrmBaseContextPluginExtensions.ExecutePluginWith<Create_Clock_entries>(context, pluginContext);

            // Assert
            var entries = service.RetrieveMultiple(new QueryExpression("imd_clockentry") { ColumnSet = new ColumnSet(true) }).Entities;
            Assert.Empty(entries);
        }

        /*
         * =========================================================================================
         * ARCHITECTURAL NOTE: CONCURRENT / TWO-DEVICE CLOCK-IN RACE CONDITION
         * =========================================================================================
         * What happens if the same user clocks in from two devices simultaneously?
         * 
         * In ClockyPlugin.Create_Clock_entries, when officeStatus == 1 (Clock-In), the plugin
         * executes:
         *     Entity val15 = new Entity("imd_clockentry");
         *     ...
         *     val3.Create(val15);
         * 
         * Notice that the plugin performs ZERO pre-create queries to verify whether an open 
         * imd_clockentry record already exists for the user. Furthermore, the SdkMessageProcessingStep
         * is registered in Asynchronous Mode (mode = 1) on the Update message of systemuser.
         * 
         * If two clock-in actions are triggered from two separate devices at the same time:
         * 1. Two separate Update requests hit the Dataverse systemuser table.
         * 2. Dataverse persists the updates and enqueues two independent asynchronous jobs 
         *    in AsyncOperationBase.
         * 3. When the asynchronous service processes these jobs, each job retrieves the user record 
         *    and unconditionally executes service.Create(val15) on imd_clockentry.
         * 4. As a result, TWO distinct open imd_clockentry records are created for the same user.
         * 
         * When the user subsequently clocks out, the plugin's query:
         *     query.AddOrder("createdon", OrderType.Descending);
         *     Entity latestOpen = openEntries.Entities.First();
         * closes only the latest record. The orphaned duplicate record remains permanently open 
         * (imd_clockout is null), corrupting employee attendance history and reporting metrics.
         * 
         * HONEST CONCLUSION:
         * The duplicate guard exists exclusively in the Canvas App frontend (via UI button states 
         * gating on loggedUserDataverse.'Office Status' <> 'Clocked-in'). Because there is no backend 
         * validation or unique constraint on active clock-in sessions, the plugin does not provide 
         * an architectural guarantee against duplicate entries.
         * =========================================================================================
         */
    }
}
