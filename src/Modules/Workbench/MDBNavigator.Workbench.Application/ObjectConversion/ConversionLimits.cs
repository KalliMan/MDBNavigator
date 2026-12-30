namespace MDBNavigator.Workbench.Application.ObjectConversion
{
    public static class ConversionLimits
    {
        public const int DefinitionMaxLength = 20_000;

        // What the browser sends back for Create.
        public const int StatementMaxLength = 100_000;

        // Of the AI service's lines on what to check.
        public const int MaxChecks = 20;
        public const int CheckMaxLength = 500;
    }
}
