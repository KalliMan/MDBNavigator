namespace MDBNavigator.Providers.MongoDb
{
    // How many commands may read a sample of documents at the same time over one shared client (MongoClusters): those of autocomplete, the
    // assistant and the insert script. One autocomplete can send two hundred, and on a slow server a few users' would hold every connection
    // of the pool. Whoever wants only a list then would wait, find the client broken, and connect anew.
    internal sealed class MongoSampling
    {
        // Of the driver's hundred connections. Two autocompletes at full speed (MongoCompletion takes four); more made neither of them faster.
        internal const int AtTheSameTime = 8;

        private readonly SemaphoreSlim _places = new(AtTheSameTime);

        // Waits for a place, for as long as the caller's own time limit in ct lasts.
        internal async Task<T> RunAsync<T>(Func<Task<T>> sample, CancellationToken ct)
        {
            await _places.WaitAsync(ct);
            try
            {
                return await sample();
            }
            finally
            {
                _places.Release();
            }
        }
    }
}
