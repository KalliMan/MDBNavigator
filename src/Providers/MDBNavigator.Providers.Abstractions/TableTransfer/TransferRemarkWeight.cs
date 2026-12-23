namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // How much a remark matters to the user who reads the review.
    public enum TransferRemarkWeight
    {
        // Good to know; nothing is lost. "Copied as text."
        Fact,
        // Something of the source won't be in the target. The user accepts it with Copy.
        Loss,
        // The copy can't be done. Copy stays disabled.
        Blocks
    }
}
