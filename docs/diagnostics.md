# Diagnostics

Mistakes in a genome or problem are reported at compile time.

| Id | Meaning |
|---|---|
| GA001 / GA002 / GA003 | Genome must be a non-generic `ref partial struct`; containing types must be `partial` |
| GA004 | Gene must be a `partial` instance property |
| GA006 / GA007 / GA008 | Invalid gene shape (e.g. `Span<T>` without `Length`) or operator parameter (e.g. non-finite σ), unsupported type, invalid binary gene (e.g. no `[Gene]`, `Bits` outside 1-52, or 1-64 for `long` / `ulong`) |
| GA009 | Invalid domain (Min > Max or not finite) |
| GA011 / GA012 / GA013 | Second crossover or mutation on a gene (only sequence mutations can be combined), operator not applicable to the gene (e.g. Gaussian mutation or uniform crossover on a permutation gene; a permutation crossover on anything else; a sequence mutation on a `ref`, value, binary or enum gene; any operator on a nested genome), bad custom operator type |
| GA014 / GA015 / GA016 | Problem without fitness, two `[Fitness]` / `[Evaluate]` methods for one genome, bad fitness signature (or `[Fitness]` on a property or field of a genome or problem) |
| GA017 (warning) | Genome fitness method should be `readonly` |
| GA018 / GA019 | Member name reserved for generated code (also `Set{Name}Length` and `{Name}MaxLength` of a variable-length gene, and `Shape`, `__shape` and `CreateProblem` in a genome with genes sized at run time); genome without genes |
| GA020 / GA021 (warning) | Problem must be a `partial class`; it should be `sealed` |
| GA022 / GA023 | Problem fitness must take a `[Genome]`, optionally followed by workspaces; genome fitness can't take parameters |
| GA024 / GA025 | Invalid `[Options]` signature; more than one `[Options]` method for the same target |
| GA026 | `[Options(typeof(X))]` where the problem has no `[Fitness]` or `[Evaluate]` method for `X` |
| GA027 (warning) | `[Options]` on a genome without its own `[Fitness]` method is unused |
| GA028 | Domain not representable in the gene type (e.g. `int` bounds outside Int32 or not whole numbers, `float` bounds beyond `float.MaxValue`) |
| GA029 | Gene item struct has a non-default layout (`LayoutKind.Explicit`, `Size`, an `[InlineArray]` of more than 1 MiB; for fields bred on their own also `LayoutKind.Auto` and `Pack`), so the offsets of its fields are not the expected ones |
| GA030 | Custom operator type is an interface or abstract class |
| GA031 | `[Fitness]` genome is less accessible than its `[Problem]` class (the generated `IProblem<T>` would not compile) |
| GA032 / GA033 | `[Domain]` on a property without `[Gene]`; integer gene without `[Domain]` |
| GA034 | Invalid enum gene: `[Binary]`, `ref` shape, `[Domain]`, or an enum with no members |
| GA035 / GA036 | Invalid `[Constraint]` / `[Repair]` / `[Initialize]` / `[Mutation]` / `[Crossover]` signature; it takes a genome the problem has no `[Fitness]` or `[Evaluate]` method for |
| GA037 / GA038 | More than one `[Repair]` (or `[Initialize]`, `[Mutation]`, `[Crossover]`) method for a genome; `[Constraint]` / `[Repair]` / `[Initialize]` / `[Mutation]` / `[Crossover]` / `[Evaluate]` / `[Workspace]` declared on a genome instead of a problem |
| GA042 | `MutationRateFactor` is negative, NaN or infinite |
| GA044 | Invalid permutation gene: not a get-only `partial Span<int>`, `[Permutation]` without `[Gene]`, `Length` below 1, or combined with `[Binary]` or `[Domain]` |
| GA045 | Invalid nested genome gene: a setter, `ref` or `Span` shape; `GenomeSpan` without `Length >= 1`; `Length` on a single child; `[Binary]`, `[Permutation]` or `[Domain]` on it; a child that is not a usable `[Genome]`, comes from another assembly or has genes sized at run time; a record beyond 1 GiB |
| GA046 | A genome contains itself directly or through other genomes, or nests more than 32 levels deep |
| GA047 (suggestion) | The domain of an integer `Span` gene fits a smaller type, which would save at least 64 bytes per individual |
| GA048 | Invalid `bool` / `BitSet` gene: `[Binary]`, `[Domain]`, `ref` or `Span<bool>` shape, missing `Length`, or a `BitSet` with a setter |
| GA049 | Invalid struct gene with its own fields: `[Domain]` on the gene, on a `bool` / enum field or on a nested struct, an enum without members, or a struct from another project |
| GA051 (suggestion) | No code in the project writes through a `Span<T>` gene, so it can be a `ReadOnlySpan<T>`. Found by an analyzer that looks at the whole project, so some IDEs show it only with full solution analysis on |
| GA052 | Invalid `[Evaluate]` method: wrong parameters, no struct returned, not one `[Fitness]` (with optional `[Descriptor]`) or at least two `[Objective]` members, combining `[Objective]` with `[Fitness]` or `[Descriptor]`, invalid `[Descriptor]` bounds/`Bins`, `[Objective]`/`[Descriptor]` outside an `[Evaluate]` struct, or a member that isn't a readable `float`, `double` or `int` |
| GA053 | Invalid `[Workspace]`: a method with parameters or a value type as result, a duplicate name, or a parameter that matches no workspace, several, or the same one as another parameter |
| GA054 (warning) | A binary gene has too few bits for its domain, so some values, including the maximum, can never occur |
| GA055 | Invalid `[Random]` method: a second one, a wrong signature (struct: `static T Name(ref Rng rng)`, genome: `void Name(ref Rng rng)`), or one the genome can't access |
| GA059 | Invalid variable-length gene: `MaxLength` on a permutation, binary, `bool`, `BitSet`, nested genome or single-value gene; `Length` together with `MaxLength`; `MinLength` without `MaxLength`; `MaxLength` below 1 or `MinLength` outside [0, `MaxLength`]; `[LengthMutation]` without `MaxLength` or with a probability outside [0, 1] |
| GA060 | A custom or permutation operator on a variable-length gene |
| GA061 | `Gene.Runtime` where it isn't supported: `MinLength`, a `BitSet`, `GenomeSpan<T>`, single-value or binary gene, or a `Span` of structs with fields bred on their own |
| GA062 | A problem evaluates a genome with genes sized at run time but has no `[Shape]` method for it |
| GA063 | Invalid `[Shape]` method: static, generic, with parameters, returning anything but a genome's generated `Shape`, a genome without runtime genes, a genome the problem doesn't evaluate, or a second one for a genome |

Invalid genes still get a throwing stub (and an invalid genome `[Fitness]` a throwing `DefaultProblem`),
so the genome keeps implementing `IGenome<T>` and you see the GA diagnostic rather than a pile of
"partial member has no implementation" or CS0311 errors at every use site.
