namespace MDBNavigator.Accounts.Demo
{
    // What happened on the public demo on one day (UTC). Totals only, nothing about anyone, so the rows are kept.
    // Written by DemoVisitCounter, with SQL that adds to the row.
    public class DemoDailyCount
    {
        public DateOnly Day { get; set; }
        // The start page was opened.
        public int PageOpens { get; set; }
        // Different browsers among those, roughly (DemoVisitCounter).
        public int Visitors { get; set; }
        // Sign-in links emailed, to new and returning visitors.
        public int LinksSent { get; set; }
        // Guest sessions started.
        public int DemoStarts { get; set; }
    }
}
