namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // Text: one sentence for the user, with a full stop. It never names a value of the table: remarks are for the review, the
    // result and the script. It may repeat names from the catalog.
    public sealed record TransferRemark(TransferRemarkWeight Weight, string Text);
}
