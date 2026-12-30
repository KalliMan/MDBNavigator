namespace MDBNavigator.Workbench.Application.ObjectConversion
{
    public static class ConversionEstimate
    {
        // Measured in the trial of 2.12a: a definition of 19,290 characters took 6,700 tokens with the reasoning, short ones 600 to 1,600;
        // this leaves room for a longer dialect.
        public static bool MayBeCutOff(int definitionLength, int maxAnswerTokens) => definitionLength / 2 + 1_500 > maxAnswerTokens;
    }
}
