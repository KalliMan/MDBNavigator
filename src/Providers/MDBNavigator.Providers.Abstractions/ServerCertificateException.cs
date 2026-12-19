using System.Security.Authentication;

namespace MDBNavigator.Providers.Abstractions
{
    // The server's certificate was refused. The message is for the user and names the host, which must not reach the log:
    // LoggedError writes an app exception's message only when it has no inner exception, so there is always one.
    public sealed class ServerCertificateException : Exception
    {
        public ServerCertificateException(string message) : base(message, new AuthenticationException()) { }

        // problems: names of X509ChainStatusFlags ("PartialChain", "NotTimeValid"), empty when only the name is wrong.
        // advice: what the user can do about it, which depends on the server type (the provider knows).
        public static ServerCertificateException For(string expectedName, bool nameMismatch, IReadOnlyCollection<string> problems, string advice)
        {
            var sentences = new List<string>();
            if (nameMismatch)
            {
                sentences.Add($"The server's certificate isn't for \"{expectedName}\".");
            }
            if (problems.Contains("NotTimeValid"))
            {
                sentences.Add("The server's certificate has expired or isn't valid yet.");
            }
            var others = problems.Where(problem => problem != "NotTimeValid").ToList();
            if (others.Count > 0)
            {
                sentences.Add($"The server's certificate isn't from an authority this server trusts ({string.Join(", ", others)}); an administrator can add the authority.");
            }
            if (sentences.Count == 0)
            {
                sentences.Add("The server sent no certificate that can be checked.");
            }
            sentences.Add(advice);
            return new ServerCertificateException(string.Join(" ", sentences));
        }
    }
}
