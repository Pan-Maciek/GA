using Microsoft.CodeAnalysis;

namespace GA.Generators;

internal static class Diagnostics
{
    private const string Category = "GA";

    private static DiagnosticDescriptor Error(string id, string title, string message) =>
        new(id, title, message, Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static DiagnosticDescriptor Warning(string id, string title, string message) =>
        new(id, title, message, Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static DiagnosticDescriptor Info(string id, string title, string message, params string[] tags) =>
        new(id, title, message, Category, DiagnosticSeverity.Info, isEnabledByDefault: true, customTags: tags);

    public static readonly DiagnosticDescriptor SmallerIntegerType = Info(
        "GA047", "Integer gene fits a smaller type",
        "The domain of gene '{0}' fits {1}: Span<{1}> would save {2} bytes per individual");

    public static readonly DiagnosticDescriptor TooFewBits = Warning(
        "GA054", "Binary gene has too few bits for its domain",
        "Binary gene '{0}' has {1} bits, but its domain needs {2}: some values, including the maximum, can never occur");

    public static readonly DiagnosticDescriptor GeneCanBeReadOnlySpan = Info(
        "GA051", "Gene can be a ReadOnlySpan",
        "Gene '{0}' is never written through: its type can be ReadOnly{1}", WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor GenomeMustBeRefPartialStruct = Error(
        "GA001", "Genome must be a ref partial struct",
        "Genome '{0}' must be declared as 'ref partial struct'");

    public static readonly DiagnosticDescriptor GenericGenomeNotSupported = Error(
        "GA002", "Generic genomes are not supported",
        "Genome '{0}' cannot be generic");

    public static readonly DiagnosticDescriptor ContainingTypeMustBePartial = Error(
        "GA003", "Containing type must be partial",
        "Type '{0}' containing genome '{1}' must be declared partial");

    public static readonly DiagnosticDescriptor GeneMustBePartialProperty = Error(
        "GA004", "Gene must be a partial instance property",
        "Gene '{0}' must be a non-static property declared 'partial' without an implementation");

    public static readonly DiagnosticDescriptor InvalidGeneShape = Error(
        "GA006", "Invalid gene property shape",
        "Gene '{0}': {1}");

    public static readonly DiagnosticDescriptor UnsupportedGeneType = Error(
        "GA007", "Unsupported gene type",
        "Gene '{0}' has unsupported type '{1}'; use float, double, an integer type up to 64 bits, bool, BitSet, an enum, or a struct of those (with fields of different types only when it is declared in the same project)");

    public static readonly DiagnosticDescriptor InvalidBinaryGene = Error(
        "GA008", "Invalid binary gene",
        "Binary gene '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidDomain = Error(
        "GA009", "Invalid gene domain",
        "Gene '{0}' has an invalid domain [{1}, {2}]; Min must be less than or equal to Max and both must be finite");

    public static readonly DiagnosticDescriptor MultipleOperators = Error(
        "GA011", "Multiple operators of the same kind",
        "Gene '{0}' declares more than one {1} operator; only sequence mutations (inversion, swap, insertion, displacement, Or-opt, scramble) can be combined");

    public static readonly DiagnosticDescriptor OperatorNotApplicable = Error(
        "GA012", "Operator not applicable",
        "Operator '{0}' cannot be applied to {1} gene '{2}'");

    public static readonly DiagnosticDescriptor InvalidCustomOperator = Error(
        "GA013", "Invalid custom operator",
        "Operator type '{0}' on gene '{1}' must implement '{2}'");

    public static readonly DiagnosticDescriptor MissingFitness = Error(
        "GA014", "Problem has no fitness method",
        "Problem '{0}' must declare at least one [Fitness] or [Evaluate] method taking a genome, e.g. 'float Error(MyGenome genome)'");

    public static readonly DiagnosticDescriptor MultipleFitness = Error(
        "GA015", "Multiple fitness methods for one genome",
        "'{0}' declares more than one [Fitness] or [Evaluate] method for genome '{1}'");

    public static readonly DiagnosticDescriptor InvalidFitnessSignature = Error(
        "GA016", "Invalid fitness method signature",
        "Fitness method '{0}' {1}");

    public static readonly DiagnosticDescriptor ProblemMustBePartialClass = Error(
        "GA020", "Problem must be a partial class",
        "Problem '{0}' must be declared as a non-static, non-generic 'partial class'");

    public static readonly DiagnosticDescriptor ProblemShouldBeSealed = Warning(
        "GA021", "Problem should be sealed",
        "Problem '{0}' should be 'sealed' so the generated evaluation loop can call its fitness methods directly");

    public static readonly DiagnosticDescriptor FitnessParameterNotGenome = Error(
        "GA022", "Fitness parameter is not a genome",
        "Fitness method '{0}' must take a single parameter whose type is marked with [Genome], optionally followed by objects that a [Workspace] method of the problem returns");

    public static readonly DiagnosticDescriptor FitnessOnGenomeWithParameters = Error(
        "GA023", "Genome fitness cannot take parameters",
        "Fitness method '{0}' on a genome cannot take parameters; move it to a [Problem] class that holds the data and take the genome as the parameter");

    public static readonly DiagnosticDescriptor InvalidOptionsMethod = Error(
        "GA024", "Invalid options method",
        "Options method '{0}' {1}");

    public static readonly DiagnosticDescriptor DuplicateOptions = Error(
        "GA025", "Duplicate options method",
        "'{0}' declares more than one [Options] method for {1}");

    public static readonly DiagnosticDescriptor OptionsTargetNotEvaluated = Error(
        "GA026", "Options target is not evaluated by the problem",
        "Options method '{0}' targets '{1}', but problem '{2}' has no [Fitness] or [Evaluate] method for that genome");

    public static readonly DiagnosticDescriptor UnusedGenomeOptions = Warning(
        "GA027", "Genome options are unused",
        "Options method '{0}' is only used by the genome's own [Fitness] shortcut, which '{1}' does not declare; put it on the [Problem] class instead");

    public static readonly DiagnosticDescriptor FitnessNotReadOnly = Warning(
        "GA017", "Fitness method should be readonly",
        "Fitness method '{0}' should be 'readonly' (or the genome declared 'readonly ref partial struct'); it runs in parallel and must not modify genes");

    public static readonly DiagnosticDescriptor ReservedMemberName = Error(
        "GA018", "Reserved member name",
        "Genome '{0}' cannot declare a member named '{1}'; the name is used by generated code");

    public static readonly DiagnosticDescriptor EmptyGenome = Error(
        "GA019", "Genome has no genes",
        "Genome '{0}' must declare at least one [Gene] property");

    public static readonly DiagnosticDescriptor DomainNotRepresentable = Error(
        "GA028", "Gene domain is not representable",
        "Gene '{0}' has domain [{1}, {2}] that cannot be used for '{3}' values: {4}");

    public static readonly DiagnosticDescriptor UnsupportedStructLayout = Error(
        "GA029", "Gene struct cannot be flattened",
        "Gene '{0}': struct '{1}' cannot be stored as a contiguous run of scalars because {2}; use the default sequential layout");

    public static readonly DiagnosticDescriptor AbstractCustomOperator = Error(
        "GA030", "Custom operator must be a concrete type",
        "Operator type '{0}' on gene '{1}' must be a concrete struct or class, not an interface or abstract class");

    public static readonly DiagnosticDescriptor GenomeLessAccessibleThanProblem = Error(
        "GA031", "Genome is less accessible than the problem",
        "Fitness method '{0}' takes genome '{1}', which is less accessible than problem '{2}', so the generated 'IProblem<{1}>' implementation would have inconsistent accessibility; make '{1}' at least as accessible as '{2}', or make '{2}' less accessible");

    public static readonly DiagnosticDescriptor DomainWithoutGene = Error(
        "GA032", "Domain without a gene",
        "Property '{0}' has [Domain] but no [Gene] attribute");

    public static readonly DiagnosticDescriptor IntegerGeneRequiresDomain = Error(
        "GA033", "Integer gene requires a domain",
        "Integer gene '{0}' must declare its range with [Domain(min, max)]; there is no default domain for integers");

    public static readonly DiagnosticDescriptor InvalidEnumGene = Error(
        "GA034", "Invalid enum gene",
        "Enum gene '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidConstraintOrRepair = Error(
        "GA035", "Invalid constraint, repair or initialize method",
        "{0} method '{1}' {2}");

    public static readonly DiagnosticDescriptor ConstraintTargetNotEvaluated = Error(
        "GA036", "Constraint, repair or initialize target is not evaluated by the problem",
        "{0} method '{1}' takes '{2}', but problem '{3}' has no [Fitness] or [Evaluate] method for that genome");

    public static readonly DiagnosticDescriptor MultipleRepairs = Error(
        "GA037", "Multiple repair or initialize methods for one genome",
        "'{0}' declares more than one [{1}] method for genome '{2}'");

    public static readonly DiagnosticDescriptor ConstraintOnGenome = Error(
        "GA038", "Constraint, repair or initialize method on a genome",
        "[{0}] method '{1}' must be declared on a [Problem] class that evaluates '{2}', not on the genome");

    public static readonly DiagnosticDescriptor InvalidMutationRateFactor = Error(
        "GA042", "Invalid mutation rate factor",
        "Gene '{0}' has MutationRateFactor {1}; it must be a finite number >= 0");

    public static readonly DiagnosticDescriptor InvalidPermutationGene = Error(
        "GA044", "Invalid permutation gene",
        "Permutation gene '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidNestedGene = Error(
        "GA045", "Invalid nested genome gene",
        "Nested genome gene '{0}': {1}");

    public static readonly DiagnosticDescriptor RecursiveGenome = Error(
        "GA046", "Genome contains itself",
        "Nested genome gene '{0}' makes genome '{1}' contain itself ({2})");

    public static readonly DiagnosticDescriptor InvalidStructGene = Error(
        "GA049", "Invalid struct gene",
        "Struct gene '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidEvaluate = Error(
        "GA052", "Invalid evaluate method",
        "Evaluate method '{0}' {1}");

    public static readonly DiagnosticDescriptor InvalidWorkspace = Error(
        "GA053", "Invalid workspace",
        "Workspace {0}");

    public static readonly DiagnosticDescriptor InvalidRandom = Error(
        "GA055", "Invalid random method",
        "Random method '{0}' {1}");

    public static readonly DiagnosticDescriptor InvalidVariableLengthGene = Error(
        "GA059", "Invalid variable-length gene",
        "Variable-length gene '{0}': {1}");

    public static readonly DiagnosticDescriptor OperatorNotForVariableLength = Error(
        "GA060", "Operator not supported on a variable-length gene",
        "Operator '{0}' cannot be applied to variable-length gene '{1}': {2}");

    public static readonly DiagnosticDescriptor InvalidRuntimeGene = Error(
        "GA061", "Invalid runtime-sized gene",
        "Gene '{0}' cannot be sized at run time: {1}");

    public static readonly DiagnosticDescriptor MissingShape = Error(
        "GA062", "Missing shape method",
        "Problem '{0}' evaluates genome '{1}', which has genes sized at run time, but has no [Shape] method: add '[Shape] {1}.Shape Shape() => new(...);'");

    public static readonly DiagnosticDescriptor InvalidShapeMethod = Error(
        "GA063", "Invalid shape method",
        "[Shape] method '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidBoolGene = Error(
        "GA048", "Invalid bool gene",
        "Bool gene '{0}': {1}");
}
