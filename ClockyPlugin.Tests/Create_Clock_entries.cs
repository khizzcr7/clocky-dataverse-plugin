using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace ClockyPlugin
{
  public class Create_Clock_entries : IPlugin
  {
    public void Execute(IServiceProvider serviceProvider)
    {
       IPluginExecutionContext context =

(IPluginExecutionContext)serviceProvider.GetService(typeof(IPluginExecutionContext));

       IOrganizationServiceFactory serviceFactory =

(IOrganizationServiceFactory)serviceProvider.GetService(typeof(IOrganizationServiceFactory));

       IOrganizationService service =
           serviceFactory.CreateOrganizationService(null);

       ITracingService tracingService =
          (ITracingService)serviceProvider.GetService(typeof(ITracingService));

       try
       {
             tracingService.Trace("PLUGIN STARTED");

             if (!context.InputParameters.Contains("Target") ||
                 !(context.InputParameters["Target"] is Entity))
                 return;

             Entity targetEntity = (Entity)context.InputParameters["Target"];

             if (targetEntity.LogicalName != "systemuser")
                 return;

             Guid userId = targetEntity.Id;

             Entity systemUser = service.Retrieve(
                "systemuser",
                userId,
                new ColumnSet(
                   "imd_officestatus",
                   "new_location",
                   "new_clockentrytime",
                   "new_clockinfrom",
                   "new_clockentrytimes" // Retrieves local time column
                )
             );

             OptionSetValue officeStatus =
               systemUser.Contains("imd_officestatus")
               ? (OptionSetValue)systemUser["imd_officestatus"]
               : null;

             if (officeStatus == null)
                 return;

         EntityReference locationRef =
           systemUser.Contains("new_location")
           ? (EntityReference)systemUser["new_location"]
           : null;

         string location = null;

         if (locationRef != null)
         {
             Entity locationRecord = service.Retrieve(
                locationRef.LogicalName,
                locationRef.Id,
                new ColumnSet("new_name")
             );

             if (locationRecord.Contains("new_name"))
                 location = locationRecord["new_name"].ToString();
         }

         if (!systemUser.Contains("new_clockentrytime"))
             return;

         DateTime clockEntryTime =
           (DateTime)systemUser["new_clockentrytime"];

         DateTime localClockEntryTime =
           systemUser.Contains("new_clockentrytimes")
           ? (DateTime)systemUser["new_clockentrytimes"]
           : clockEntryTime;

         // ============================================================
         // CHECK APPROVED HALF DAY LEAVE
         // ============================================================

         bool isHalfDayLeave = false;
         bool isFirstHalfLeave = false;
         bool isSecondHalfLeave = false;

         QueryExpression leaveQuery = new QueryExpression("new_leaverequest");
         leaveQuery.ColumnSet = new ColumnSet("new_halftype");

        leaveQuery.Criteria.AddCondition("new_user", ConditionOperator.Equal, userId);
        leaveQuery.Criteria.AddCondition("new_status", ConditionOperator.Equal,
100000002); // Approved

          leaveQuery.Criteria.AddCondition("new_leavedaytype", ConditionOperator.Equal,
100000001); // Half Day
          leaveQuery.Criteria.AddCondition("new_leavefrom", ConditionOperator.OnOrBefore,
clockEntryTime.Date);
          leaveQuery.Criteria.AddCondition("new_leaveto", ConditionOperator.OnOrAfter,
clockEntryTime.Date);

         EntityCollection leaveResults = service.RetrieveMultiple(leaveQuery);

         if (leaveResults.Entities.Count > 0)
         {
             isHalfDayLeave = true;

           int halfType = ((OptionSetValue)leaveResults.Entities[0]["new_halftype"]).Value;

           if (halfType == 1)
               isFirstHalfLeave = true;
           else
               isSecondHalfLeave = true;
         }
         // ============================================================
         // CLOCK IN
         // ============================================================
         if (officeStatus.Value == 1)
         {
             OptionSetValue clockInStatus =
GetClockInStatus(clockEntryTime,location,isHalfDayLeave,isFirstHalfLeave,isSecondHalfLeave
);

           int clockInFrom =
              systemUser.Contains("new_clockinfrom")
              ? ((OptionSetValue)systemUser["new_clockinfrom"]).Value
              : -1;

           OptionSetValue entryType;

           if (clockInFrom == 100000000)
               entryType = new OptionSetValue(100000001); // Work From Home
           else
               entryType = new OptionSetValue(100000000); // Office Hours
           // CREATE CLOCK ENTRY
           Entity clockEntry = new Entity("imd_clockentry");

           clockEntry["imd_employee"] = new EntityReference("systemuser", userId);

            clockEntry["ownerid"] = new EntityReference("systemuser", userId);
            clockEntry["imd_clockin"] = clockEntryTime;
            clockEntry["new_clockinstatus"] = clockInStatus;
            clockEntry["new_entrytype"] = entryType;// Entry Day Type
            if (location == "Pakistan" && isHalfDayLeave)
                clockEntry["new_entrydaytype"] = new OptionSetValue(100000000); // Half Day
            else
                clockEntry["new_entrydaytype"] = new OptionSetValue(100000001); // Full Day
            clockEntry["new_clockin"] = localClockEntryTime;

            Guid createdId = service.Create(clockEntry);
            tracingService.Trace("Clock entry created: " + createdId);

            // ========================================================
            // VIOLATION LOGIC (US)
            // ========================================================
            if (location == "Chicago" || location == "US")
            {
                TimeSpan timeOnly = clockEntryTime.TimeOfDay;

               TimeSpan graceStart = new TimeSpan(8, 10, 0);
               TimeSpan graceEnd = new TimeSpan(8, 15, 0);

               OptionSetValue violationType = null;

               if (timeOnly >= graceStart && timeOnly <= graceEnd)
                   violationType = new OptionSetValue(198380000);
               else if (timeOnly > graceEnd)
                   violationType = new OptionSetValue(198380001);

                tracingService.Trace(
                   $"[Violation Check US] Time: {timeOnly}, ViolationType: {(violationType == null
? "None" : violationType.Value.ToString())}"
                );

                if (violationType != null)
                {
                    Entity violation = new Entity("new_monthlyviolation");
                    violation["new_userid"] = new EntityReference("systemuser", userId);
                    violation["new_violationdate"] = clockEntryTime.Date;
                    violation["new_violationtype"] = violationType;
                    violation["new_halfdayunpaiddeducted"] = violationType.Value == 198380001;
                    violation["new_violatedclockentryid"] = new EntityReference("imd_clockentry",
createdId); //Clock entry lookup

                 Guid violationId = service.Create(violation);

               tracingService.Trace(
                  $"[Violation Created] Id: {violationId}, ClockEntryId: {createdId},
HalfDayDeducted: {violationType.Value == 198380001}"
               );

                DateTime firstDayOfMonth = new DateTime(clockEntryTime.Year,
clockEntryTime.Month, 1);
                DateTime firstDayNextMonth = firstDayOfMonth.AddMonths(1);

                QueryExpression violationQuery = new
QueryExpression("new_monthlyviolation");
                violationQuery.ColumnSet = new ColumnSet(false);
                violationQuery.Criteria.AddCondition("new_userid", ConditionOperator.Equal,
userId);
                violationQuery.Criteria.AddCondition("new_violationtype",
ConditionOperator.Equal, 198380000);
                violationQuery.Criteria.AddCondition("new_violationdate",
ConditionOperator.OnOrAfter, firstDayOfMonth);
                violationQuery.Criteria.AddCondition("new_violationdate",
ConditionOperator.LessThan, firstDayNextMonth);

                 EntityCollection results = service.RetrieveMultiple(violationQuery);
                 int graceCount = results.Entities.Count;

                 tracingService.Trace($"[Grace Count] This month: {graceCount}");

                 if (graceCount > 3)
                 {
                     Entity updateViolation = new Entity("new_monthlyviolation", violationId);
                     updateViolation["new_halfdayunpaiddeducted"] = true;
                     service.Update(updateViolation);

                   tracingService.Trace($"[Escalation] Grace violations exceeded 3,
HalfDayDeducted set to true on violation {violationId}");
                }
             }
          }
          // ========================================================
          // VIOLATION LOGIC (PAKISTAN)
          // ========================================================
          else if (location == "Pakistan")

            {
                TimeSpan timeOnly = clockEntryTime.TimeOfDay;

                // Grace period starts at 4:01 PM and ends at 4:15 PM
                TimeSpan graceStart;
                TimeSpan graceEnd;

                // First Half Leave (Working Second Half)
                if (isHalfDayLeave && isFirstHalfLeave)
                {
                    graceStart = new TimeSpan(20, 31, 0);
                    graceEnd = new TimeSpan(20, 45, 0);
                }
                else
                {
                    // Full Day OR Second Half Leave
                    graceStart = new TimeSpan(16, 1, 0);
                    graceEnd = new TimeSpan(16, 15, 0);
                }

                OptionSetValue violationType = null;

                if (timeOnly >= graceStart && timeOnly <= graceEnd)
                    violationType = new OptionSetValue(198380000); // Grace period used
Violation
                else if (timeOnly > graceEnd)
                   violationType = new OptionSetValue(198380001); // Late After Grace Violation

                tracingService.Trace(
                   $"[Violation Check PK] Time: {timeOnly}, ViolationType: {(violationType == null
? "None" : violationType.Value.ToString())}"
                );

                if (violationType != null)
                {
                    Entity violation = new Entity("new_monthlyviolation");
                    violation["new_userid"] = new EntityReference("systemuser", userId);
                    violation["new_violationdate"] = clockEntryTime.Date;
                    violation["new_violationtype"] = violationType;
                    violation["new_halfdayunpaiddeducted"] = violationType.Value == 198380001;
                    violation["new_violatedclockentryid"] =new EntityReference("imd_clockentry",
createdId); //Clock Entry Lookup

                  Guid violationId = service.Create(violation);

               tracingService.Trace(
                  $"[Violation Created PK] Id: {violationId}, ClockEntryId: {createdId},
HalfDayDeducted: {violationType.Value == 198380001}"
               );

                DateTime firstDayOfMonth = new DateTime(clockEntryTime.Year,
clockEntryTime.Month, 1);
                DateTime firstDayNextMonth = firstDayOfMonth.AddMonths(1);

                QueryExpression violationQuery = new
QueryExpression("new_monthlyviolation");
                violationQuery.ColumnSet = new ColumnSet(false);
                violationQuery.Criteria.AddCondition("new_userid", ConditionOperator.Equal,
userId);
                violationQuery.Criteria.AddCondition("new_violationtype",
ConditionOperator.Equal, 198380000);
                violationQuery.Criteria.AddCondition("new_violationdate",
ConditionOperator.OnOrAfter, firstDayOfMonth);
                violationQuery.Criteria.AddCondition("new_violationdate",
ConditionOperator.LessThan, firstDayNextMonth);
                // --- NEW LOGIC: Ignore Reconciled Violations ---
                FilterExpression reconciledFilter = new FilterExpression(LogicalOperator.Or);
                reconciledFilter.AddCondition("new_isreconciledviolation",
ConditionOperator.Equal, false);
                reconciledFilter.AddCondition("new_isreconciledviolation",
ConditionOperator.Null);
                violationQuery.Criteria.AddFilter(reconciledFilter);
                // -----------------------------------------------

                 EntityCollection results = service.RetrieveMultiple(violationQuery);
                 int graceCount = results.Entities.Count;

                 tracingService.Trace($"[Grace Count PK] This month: {graceCount}");

                 if (graceCount > 0 && graceCount % 3 == 0)
                 {
                     Entity updateViolation = new Entity("new_monthlyviolation", violationId);
                     updateViolation["new_halfdayunpaiddeducted"] = true;
                     service.Update(updateViolation);

                   tracingService.Trace($"[Escalation PK] Grace violation count hit
{graceCount}. HalfDayDeducted set to true on violation {violationId}");
                }

               }
            }
            else //If its Canada or any other location; they will be using US timings
            {
               TimeSpan timeOnly = clockEntryTime.TimeOfDay;

               TimeSpan graceStart = new TimeSpan(8, 10, 0);
               TimeSpan graceEnd = new TimeSpan(8, 15, 0);

               OptionSetValue violationType = null;

               if (timeOnly >= graceStart && timeOnly <= graceEnd)
                   violationType = new OptionSetValue(198380000);
               else if (timeOnly > graceEnd)
                   violationType = new OptionSetValue(198380001);

                tracingService.Trace(
                   $"[Violation Check US] Time: {timeOnly}, ViolationType: {(violationType == null
? "None" : violationType.Value.ToString())}"
                );

                if (violationType != null)
                {
                    Entity violation = new Entity("new_monthlyviolation");
                    violation["new_userid"] = new EntityReference("systemuser", userId);
                    violation["new_violationdate"] = clockEntryTime.Date;
                    violation["new_violationtype"] = violationType;
                    violation["new_halfdayunpaiddeducted"] = violationType.Value == 198380001;
                    violation["new_violatedclockentryid"] = new EntityReference("imd_clockentry",
createdId); //Clock entry lookup

                   Guid violationId = service.Create(violation);

               tracingService.Trace(
                  $"[Violation Created] Id: {violationId}, ClockEntryId: {createdId},
HalfDayDeducted: {violationType.Value == 198380001}"
               );

                DateTime firstDayOfMonth = new DateTime(clockEntryTime.Year,
clockEntryTime.Month, 1);
                DateTime firstDayNextMonth = firstDayOfMonth.AddMonths(1);

               QueryExpression violationQuery = new
QueryExpression("new_monthlyviolation");

                  violationQuery.ColumnSet = new ColumnSet(false);
                  violationQuery.Criteria.AddCondition("new_userid", ConditionOperator.Equal,
userId);
                violationQuery.Criteria.AddCondition("new_violationtype",
ConditionOperator.Equal, 198380000);
                violationQuery.Criteria.AddCondition("new_violationdate",
ConditionOperator.OnOrAfter, firstDayOfMonth);
                violationQuery.Criteria.AddCondition("new_violationdate",
ConditionOperator.LessThan, firstDayNextMonth);

                  EntityCollection results = service.RetrieveMultiple(violationQuery);
                  int graceCount = results.Entities.Count;

                  tracingService.Trace($"[Grace Count] This month: {graceCount}");

                  if (graceCount > 3)
                  {
                      Entity updateViolation = new Entity("new_monthlyviolation", violationId);
                      updateViolation["new_halfdayunpaiddeducted"] = true;
                      service.Update(updateViolation);

                 tracingService.Trace($"[Escalation] Grace violations exceeded 3,
HalfDayDeducted set to true on violation {violationId}");
               }
             }
          }
          UpdateUserMonthlyViolationCount(service, userId, clockEntryTime, tracingService);
        }

           // ============================================================
           // CLOCK OUT
           // ============================================================
           else if (officeStatus.Value == 2)
           {
              QueryExpression query = new QueryExpression("imd_clockentry");

           query.ColumnSet = new ColumnSet("imd_clockentryid", "imd_clockin",
"imd_clockout");
           query.Criteria.AddCondition("imd_employee", ConditionOperator.Equal, userId);
           query.Criteria.AddCondition("imd_clockout", ConditionOperator.Null);
           query.AddOrder("createdon", OrderType.Descending);

             EntityCollection results = service.RetrieveMultiple(query);

               if (results.Entities.Count == 0)
                   return;

               Entity openEntry = results.Entities.First();

          OptionSetValue clockOutStatus =
GetClockOutStatus(clockEntryTime,location,isHalfDayLeave,isFirstHalfLeave,isSecondHalfLeav
e);

               string duration = "0";

               if (openEntry.Contains("imd_clockin"))
               {
                   DateTime clockIn = (DateTime)openEntry["imd_clockin"];
                   double hours = (clockEntryTime - clockIn).TotalHours;
                   duration = Math.Round(hours, 2).ToString();
               }

               Entity update = new Entity("imd_clockentry", openEntry.Id);

               update["imd_clockout"] = clockEntryTime;
               update["new_clockoutstatus"] = clockOutStatus;
               update["new_durationstring"] = duration;
               update["new_clockout"] = localClockEntryTime;

               service.Update(update);
             }
           }
           catch (Exception ex)
           {
             tracingService.Trace("PLUGIN ERROR: " + ex.ToString());
             throw new InvalidPluginExecutionException("Error in Create_Clock_entries plugin.",
ex);
           }
       }

     // ============================================================
     // CLOCK IN STATUS
     // ============================================================
     private OptionSetValue GetClockInStatus(DateTime localTime,string location,bool
isHalfDayLeave,bool isFirstHalfLeave,bool isSecondHalfLeave)
     {
        TimeSpan time = localTime.TimeOfDay;

    // US Logic
    if (location == "Chicago" || location == "US")
    {
        if (time < new TimeSpan(8, 0, 0)) return new OptionSetValue(1); // Early
        if (time <= new TimeSpan(8, 10, 0)) return new OptionSetValue(2); // On Time
        return new OptionSetValue(3); // Late
    }

    // Pakistan Logic
    // Pakistan Logic
    else if (location == "Pakistan")
    {
       // First Half Leave (Working Second Half)
       if (isHalfDayLeave && isFirstHalfLeave)
       {
           if (time < new TimeSpan(20, 30, 0))
               return new OptionSetValue(1); // Early

          if (time < new TimeSpan(20, 31, 0))
              return new OptionSetValue(2); // On Time (8:30 only)

          return new OptionSetValue(3); // Late
      }

      // Full Day OR Second Half Leave
      if (time < new TimeSpan(16, 0, 0))
          return new OptionSetValue(1);

      if (time < new TimeSpan(16, 1, 0))
          return new OptionSetValue(2);

       return new OptionSetValue(3);
    }
    else // For any other location other than US and Pakistan
    {
       if (time < new TimeSpan(8, 0, 0)) return new OptionSetValue(1); // Early
       if (time <= new TimeSpan(8, 10, 0)) return new OptionSetValue(2); // On Time
       return new OptionSetValue(3); // Late
    }

    return new OptionSetValue(2);
}

// ============================================================

     // CLOCK OUT STATUS
     // ============================================================
     private OptionSetValue GetClockOutStatus(DateTime localTime, string location,bool
isHalfDayLeave,bool isFirstHalfLeave,bool isSecondHalfLeave)
     {
        TimeSpan time = localTime.TimeOfDay;

       if (location == "Chicago" || location == "US")
       {
           if (time < new TimeSpan(17, 0, 0)) return new OptionSetValue(1); // Early
           if (time <= new TimeSpan(17, 10, 0)) return new OptionSetValue(2); // On Time
           return new OptionSetValue(3); // Late
       }

       // Pakistan Logic
       else if (location == "Pakistan")
       {
          // Second Half Leave (Working First Half)
          if (isHalfDayLeave && isSecondHalfLeave)
          {
              if (time < new TimeSpan(20, 30, 0))
                  return new OptionSetValue(1); // Early

             if (time <= new TimeSpan(20, 40, 0))
                 return new OptionSetValue(2); // On Time

             return new OptionSetValue(3); // Late
         }

         // Full Day OR First Half Leave
         if (time > new TimeSpan(12, 0, 0) || time < new TimeSpan(1, 0, 0))
             return new OptionSetValue(1);

         if (time >= new TimeSpan(1, 0, 0) && time <= new TimeSpan(1, 10, 0))
             return new OptionSetValue(2);

         return new OptionSetValue(3);
       }
       else // For any other Loc other than US and Pak
       {
          if (time < new TimeSpan(17, 0, 0)) return new OptionSetValue(1); // Early
          if (time <= new TimeSpan(17, 10, 0)) return new OptionSetValue(2); // On Time
          return new OptionSetValue(3); // Late
       }

        return new OptionSetValue(2);
     }
     // ============================================================
     // UPDATE MONTHLY VIOLATION COUNT ON SYSTEMUSER
     // ============================================================
     private void UpdateUserMonthlyViolationCount(IOrganizationService service, Guid userId,
DateTime clockEntryTime, ITracingService tracingService)
     {
        DateTime firstDayOfMonth = new DateTime(clockEntryTime.Year,
clockEntryTime.Month, 1);
        DateTime firstDayNextMonth = firstDayOfMonth.AddMonths(1);

        QueryExpression countQuery = new QueryExpression("new_monthlyviolation");
        countQuery.ColumnSet = new ColumnSet(false);
        countQuery.Criteria.AddCondition("new_userid", ConditionOperator.Equal, userId);
        countQuery.Criteria.AddCondition("new_violationtype", ConditionOperator.Equal,
198380000); // Grace Period Use
        countQuery.Criteria.AddCondition("new_violationdate", ConditionOperator.OnOrAfter,
firstDayOfMonth);
        countQuery.Criteria.AddCondition("new_violationdate", ConditionOperator.LessThan,
firstDayNextMonth);

          // Ignore Reconciled
          FilterExpression reconciledFilter = new FilterExpression(LogicalOperator.Or);
          reconciledFilter.AddCondition("new_isreconciledviolation", ConditionOperator.Equal,
false);
          reconciledFilter.AddCondition("new_isreconciledviolation", ConditionOperator.Null);
          countQuery.Criteria.AddFilter(reconciledFilter);

          EntityCollection results = service.RetrieveMultiple(countQuery);
          int currentMonthCount = results.Entities.Count;

          Entity updateUser = new Entity("systemuser", userId);
          updateUser["new_currentmonthlyviolationcount"] = currentMonthCount;
          service.Update(updateUser);

      tracingService.Trace($"[User Count Update] Reset/Updated
new_currentmonthlyviolationcount to {currentMonthCount} for user {userId}");
    }
  }
}
