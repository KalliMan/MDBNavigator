namespace MDBNavigator.Providers.Abstractions.Schema
{
    public class DbTable : DbObjectBase
    {
        // One of the tables a partitioned table is stored in. Only PostgreSQL lists those as tables. Reading the partitioned
        // table gives their rows too, so a copy of many tables leaves them out.
        public bool IsPartition { get; set; }
    }
}
