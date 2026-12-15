using System.CommandLine;
using System.CommandLine.Parsing;
using NexusMods.Sdk.Localization;

namespace NexusMods.SingleProcess;

// The current System.CommandLine Russian satellite contains English help and parser messages.
internal sealed class CliLocalization : LocalizationResources
{
    public override string HelpOptionDescription() => UiText.CliHelpOptionDescription;
    public override string HelpUsageTitle() => UiText.CliHelpUsageTitle;
    public override string HelpDescriptionTitle() => UiText.CliHelpDescriptionTitle;
    public override string HelpUsageOptions() => UiText.CliHelpUsageOptions;
    public override string HelpUsageCommand() => UiText.CliHelpUsageCommand;
    public override string HelpUsageAdditionalArguments() => UiText.CliHelpUsageAdditionalArguments;
    public override string HelpArgumentsTitle() => UiText.CliHelpArgumentsTitle;
    public override string HelpOptionsTitle() => UiText.CliHelpOptionsTitle;
    public override string HelpOptionsRequiredLabel() => UiText.CliHelpOptionsRequiredLabel;
    public override string HelpArgumentDefaultValueLabel() => UiText.CliHelpArgumentDefaultValueLabel;
    public override string HelpCommandsTitle() => UiText.CliHelpCommandsTitle;
    public override string HelpAdditionalArgumentsTitle() => UiText.CliHelpAdditionalArgumentsTitle;
    public override string HelpAdditionalArgumentsDescription() => UiText.CliHelpAdditionalArgumentsDescription;
    public override string RequiredCommandWasNotProvided() => UiText.CliRequiredCommandWasNotProvided;
    public override string VersionOptionDescription() => UiText.CliVersionOptionDescription;
    public override string ExceptionHandlerHeader() => UiText.CliExceptionHandlerHeader;
    public override string DirectoryDoesNotExist(string path) => string.Format(UiText.CliDirectoryDoesNotExist, path);
    public override string FileDoesNotExist(string filePath) => string.Format(UiText.CliFileDoesNotExist, filePath);
    public override string FileOrDirectoryDoesNotExist(string path) => string.Format(UiText.CliFileOrDirectoryDoesNotExist, path);
    public override string InvalidCharactersInPath(char invalidChar) => string.Format(UiText.CliInvalidCharactersInPath, invalidChar);
    public override string InvalidCharactersInFileName(char invalidChar) => string.Format(UiText.CliInvalidCharactersInFileName, invalidChar);
    public override string UnrecognizedCommandOrArgument(string arg) => string.Format(UiText.CliUnrecognizedCommandOrArgument, arg);
    public override string UnrecognizedArgument(string unrecognizedArg, IReadOnlyCollection<string> allowedValues) => string.Format(UiText.CliUnrecognizedArgument, unrecognizedArg, string.Join(", ", allowedValues));
    public override string ResponseFileNotFound(string filePath) => string.Format(UiText.CliResponseFileNotFound, filePath);
    public override string ErrorReadingResponseFile(string filePath, IOException e) => string.Format(UiText.CliErrorReadingResponseFile, filePath, e.Message);
    public override string SuggestionsTokenNotMatched(string token) => string.Format(UiText.CliSuggestionsTokenNotMatched, token);
    public override string VersionOptionCannotBeCombinedWithOtherArguments(string optionAlias) => string.Format(UiText.CliVersionOptionCannotBeCombinedWithOtherArguments, optionAlias);
    public override string ArgumentConversionCannotParse(string value, Type expectedType) => string.Format(UiText.CliArgumentConversionCannotParse, value, expectedType.Name);
    public override string ArgumentConversionCannotParseForCommand(string value, string commandAlias, Type expectedType) => string.Format(UiText.CliArgumentConversionCannotParseForCommand, value, commandAlias, expectedType.Name);
    public override string ArgumentConversionCannotParseForOption(string value, string optionAlias, Type expectedType) => string.Format(UiText.CliArgumentConversionCannotParseForOption, value, optionAlias, expectedType.Name);
    public override string ExpectsOneArgument(SymbolResult symbolResult) => string.Format(UiText.CliExpectsOneArgument, symbolResult.Symbol.Name);
    public override string NoArgumentProvided(SymbolResult symbolResult) => string.Format(UiText.CliNoArgumentProvided, symbolResult.Symbol.Name);
    public override string RequiredArgumentMissing(SymbolResult symbolResult) => string.Format(UiText.CliRequiredArgumentMissing, symbolResult.Symbol.Name);
    public override string ExpectsFewerArguments(Token token, int providedNumberOfValues, int maximumNumberOfValues) => string.Format(UiText.CliExpectsFewerArguments, token, providedNumberOfValues, maximumNumberOfValues);
}
