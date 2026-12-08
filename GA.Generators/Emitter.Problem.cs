using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using static GA.Generators.Layout;
using static GA.Generators.Text;

namespace GA.Generators;

internal static partial class Emitter
{
    public static string EmitProblem(ProblemModel model)
    {
        var w = new CodeWriter();
        OpenFile(w, model.Namespace, model.ContainingTypes);

        // The methods of the problem that apply to one fitness method's genome.
        (List<ConstraintModel> Constraints, RepairModel? Repair, RepairModel? Random, InitializeModel? Initialize) For(FitnessModel f) => (
            model.Constraints.Where(c => c.GenomeType == f.GenomeType).ToList(),
            model.Repairs.FirstOrDefault(r => r.GenomeType == f.GenomeType),
            model.Randomizers.FirstOrDefault(r => r.GenomeType == f.GenomeType),
            model.Initializers.FirstOrDefault(r => r.GenomeType == f.GenomeType));

        w.Line("// -----------------------------------------------------------------------------");
        w.Line($"// Problem {model.Name} evaluates:");
        foreach (var f in model.Fitness)
        {
            string genome = ShortName(f.GenomeType!);
            w.Line($"//   {genome,-24} with {f.MethodName}({f.ArgumentPrefix}{genome}){(f.FitnessMember is null ? "" : "." + f.FitnessMember)}, {(f.Minimize ? "minimized" : "maximized")}");
            var (ownConstraints, repair, random, init) = For(f);
            var constraints = f.ConstraintMembers.Select(c => $"{f.MethodName}.{c}").Concat(ownConstraints.Select(c => c.MethodName)).ToList();
            if (constraints.Count > 0)
                w.Line($"//   {"",-24}   subject to {string.Join(", ", constraints)} (Deb's feasibility rules)");
            if (repair is not null)
                w.Line($"//   {"",-24}   repaired by {repair.MethodName}() before evaluation");
            if (random is not null)
                w.Line($"//   {"",-24}   initial population created by {random.MethodName}()");
            if (init is not null)
                w.Line($"//   {"",-24}   initial population seeded by {init.MethodName}()");
        }
        w.Block("""
            //
            // The engine calls IProblem<T>.Evaluate once per chunk of individuals; the loop below
            // calls the fitness method directly (no virtual call per individual). Chunks are evaluated
            // in parallel, so fitness methods must be safe to run concurrently.
            // -----------------------------------------------------------------------------
            """);
        w.Line(GeneratedCode);
        string interfaces = string.Join(", ", model.Fitness.Select(f => $"global::GA.IProblem<{f.GenomeType}>"));
        w.Line(model.Fitness.Length == 0 ? $"partial class {model.Name}" : $"partial class {model.Name} : {interfaces}");
        w.Open();
        bool first = true;
        foreach (var f in model.Fitness)
        {
            if (!first) w.Line();
            first = false;
            string signature = $"{f.MethodName}({ShortName(f.GenomeType!)})";
            var options = model.Options.FirstOrDefault(o => o.GenomeType == f.GenomeType)
                ?? model.Options.FirstOrDefault(o => o.GenomeType is null);
            var shape = model.Shapes.FirstOrDefault(x => x.GenomeType == f.GenomeType);
            bool sized = shape is not null;
            string? shapeDefaults = shape is null ? null
                : shape.MethodName is { } method ? $"this.{method}().RecommendedOptions"
                : $"((global::GA.IProblem<{f.GenomeType}>)this).CreateShape()!.RecommendedOptions";
            var (expr, doc) = OptionsCall(options, f.GenomeType!, receiver: "this", shapeDefaults);
            EmitProblemMembers(w, f.GenomeType!, f, receiver: "this", signature, expr, doc, explicitInterface: true, sized);
            if (shape is not null) EmitCreateShape(w, f.GenomeType!, shape.MethodName);
            var (constraints, repair, randomize, initialize) = For(f);
            EmitConstraintMembers(w, f.GenomeType!, f, constraints, sized);
            if (repair is not null)
                EmitRepair(w, f.GenomeType!, repair, sized);
            if (initialize is not null)
                EmitInitialize(w, f.GenomeType!, initialize, sized);
            if (randomize is not null)
                EmitRepair(w, f.GenomeType!, randomize, sized, "Randomize", "of the initial population, instead of the genome's own Randomize");
        }
        foreach (var workspace in model.Workspaces) EmitWorkspace(w, workspace);
        if (model.Constraints.Length > 0 || model.Fitness.Any(f => f.ConstraintMembers.Length > 0))
        {
            w.Block($$"""

                /// <summary>A constraint's value as a violation: &lt;= 0 is satisfied (0), NaN is infinitely violated.</summary>
                {{AggressiveInlining}}
                private static double __Violation(double value) => value > 0 ? value : double.IsNaN(value) ? double.PositiveInfinity : 0;
                """);
        }
        w.Close();

        CloseFile(w, model.Namespace, model.ContainingTypes);
        return w.ToString();
    }

    /// <summary>Emits Goal and the batched Evaluate loop of an <c>IProblem&lt;TGenome&gt;</c> implementation.</summary>
    private static void EmitProblemMembers(
        CodeWriter w, string genomeType, FitnessModel f, string? receiver, string signature,
        string optionsExpression, string optionsDoc, bool explicitInterface = false, bool sized = false)
    {
        string iface = $"global::GA.IProblem<{genomeType}>";
        string goalName = explicitInterface ? $"{iface}.Goal" : "Goal";
        string optionsName = explicitInterface ? $"{iface}.CreateOptions" : "CreateOptions";
        string evaluateName = explicitInterface ? $"{iface}.Evaluate" : "Evaluate";
        string modifier = explicitInterface ? "" : "public ";

        string source = f.FitnessMember is null ? "of" : $"on <c>{f.FitnessMember}</c>, returned by";
        string scores = f.Minimize
            ? "the result is negated because the goal is Minimize."
            : "the goal is Maximize, so the result is used as is.";
        w.Block($$"""
            /// <summary>Taken from the <c>[Fitness]</c> attribute {{source}} <c>{{Xml(signature)}}</c>.</summary>
            {{modifier}}global::GA.Goal {{goalName}} => global::GA.Goal.{{(f.Minimize ? "Minimize" : "Maximize")}};

            /// <summary>GA parameters used when none are passed to the engine.</summary>
            /// <remarks>{{optionsDoc}}</remarks>
            {{modifier}}global::GA.GaOptions {{optionsName}}() => {{optionsExpression}};

            /// <summary>Scores individuals [<paramref name="start"/>, <paramref name="end"/>) with <c>{{Xml(signature)}}</c>.</summary>
            /// <remarks>
            /// Scores are canonical (higher is better): {{scores}}
            /// NaN is mapped to negative infinity so a broken individual never wins a tournament.
            /// </remarks>
            {{modifier}}void {{evaluateName}}(global::GA.PopulationStorage population, global::System.Span<double> scores, int start, int end)
            """);
        w.Open();
        OpenLoop(w, genomeType, f.Extra.Workspaces, sized);
        w.Line("// The genome is a view over the population storage: nothing is copied.");
        EmitScore(w, f, receiver);
        w.Close();
        w.Close();
    }

    /// <summary>Emits the loop over a chunk; the thread's workspaces are looked up once, before it.</summary>
    /// <param name="sized">The genome has genes sized at run time: the stride and the shape of the views come from the population.</param>
    private static void OpenLoop(CodeWriter w, string genomeType, IEnumerable<string> workspaces, bool sized)
    {
        foreach (string workspace in workspaces.Distinct())
            w.Line($"var {WorkspaceModel.Local(workspace)} = this.{WorkspaceModel.Property(workspace)};");
        w.Line($"ref byte __record = ref population.RecordRange<{genomeType}>(start, end);");
        if (sized)
        {
            w.Line("// The records are laid out by the population's shape, which every view carries.");
            w.Line("var __shape = population.Shape;");
            w.Line("int __stride = population.RecordSize;");
        }
        w.Line($"for (int i = start; i < end; i++, __record = ref {Unsafe}.Add(ref __record, {(sized ? "__stride" : $"{genomeType}.RecordSize")}))");
        w.Open();
        w.Line(sized ? $"var genome = {genomeType}.Create(ref __record, __shape);" : $"var genome = {genomeType}.Create(ref __record);");
    }

    /// <summary>CreateShape of a genome with genes sized at run time: calls the [Shape] method, or throws when there is none (GA062).</summary>
    private static void EmitCreateShape(CodeWriter w, string genomeType, string? method)
    {
        string genome = ShortName(genomeType);
        w.Line();
        if (method is null)
        {
            w.Line("/// <remarks>The problem has no valid <c>[Shape]</c> method for this genome (see the GA diagnostics); this throws.</remarks>");
            w.Line($"global::GA.GenomeShape? global::GA.IProblem<{genomeType}>.CreateShape() => throw new global::System.InvalidOperationException(\"{genome} has genes sized at run time, but the problem has no [Shape] method for it.\");");
            return;
        }
        w.Line($"/// <summary>The lengths of the genes of <c>{Xml(genome)}</c> that are sized at run time, from <c>[Shape]</c> <c>{method}()</c>.</summary>");
        w.Line($"global::GA.GenomeShape? global::GA.IProblem<{genomeType}>.CreateShape() => this.{method}();");
    }

    /// <summary>Calls the [Fitness] or [Evaluate] method (whose <c>result</c> stays in scope) and stores the canonical score.</summary>
    private static void EmitScore(CodeWriter w, FitnessModel f, string? receiver)
    {
        // The genome is a local, so 'in' and 'ref readonly' parameters get a variable (CS9193).
        string call = receiver is null
            ? $"{f.ArgumentPrefix}genome.{f.MethodName}()"
            : $"{receiver}.{f.MethodName}({f.ArgumentPrefix}genome{f.Extra.Text})";
        if (f.FitnessMember is not null)
        {
            w.Line($"var result = {call};");
            call = $"(double)result.{f.FitnessMember}"; // before negating: an int has no -int.MinValue
        }
        w.Line($"double score = {(f.Minimize ? "-" : "")}{call};");
        w.Line("scores[i] = double.IsNaN(score) ? double.NegativeInfinity : score;");
    }

    /// <summary>The thread's object of a [Workspace] method.</summary>
    private static void EmitWorkspace(CodeWriter w, WorkspaceModel workspace)
    {
        string type = $"global::System.Threading.ThreadLocal<{workspace.Type}>";
        string property = WorkspaceModel.Property(workspace.MethodName), field = property + "_threads";
        w.Block($$"""

            private {{type}}? {{field}};

            /// <summary>The object that <c>{{workspace.MethodName}}()</c> created for this thread and problem; created when first needed.</summary>
            private {{workspace.Type}} {{property}}
                => ({{field}} ?? global::System.Threading.Interlocked.CompareExchange(ref {{field}}, new {{type}}({{workspace.MethodName}}), null) ?? {{field}}).Value!;
            """);
    }

    /// <summary>HasConstraints and the batched EvaluateConstraints loop, summing every [Constraint] method of the genome.</summary>
    /// <remarks>With an [Evaluate] method that has constraints, also the loop that gets scores and violations from one call.</remarks>
    private static void EmitConstraintMembers(CodeWriter w, string genomeType, FitnessModel f, List<ConstraintModel> constraints, bool sized)
    {
        if (constraints.Count == 0 && f.ConstraintMembers.Length == 0) return;
        string iface = $"global::GA.IProblem<{genomeType}>";
        string names = string.Join(", ", f.ConstraintMembers.Select(c => $"<c>{f.MethodName}().{c}</c>").Concat(constraints.Select(c => $"<c>{c.MethodName}</c>")));
        var workspaces = constraints.SelectMany(c => c.Extra.Workspaces).ToList();
        if (f.ConstraintMembers.Length > 0) workspaces.InsertRange(0, f.Extra.Workspaces);

        w.Block($$"""

            /// <summary>True: violations come from {{names}}.</summary>
            bool {{iface}}.HasConstraints => true;

            /// <summary>Sums the violations of {{names}} for individuals [<paramref name="start"/>, <paramref name="end"/>).</summary>
            /// <remarks>
            /// Each value &lt;= 0 counts as satisfied (0) and NaN as infinitely violated. The engine ranks genomes by
            /// total violation first and fitness second, so feasible genomes always beat infeasible ones.
            /// </remarks>
            void {{iface}}.EvaluateConstraints(global::GA.PopulationStorage population, global::System.Span<double> violations, int start, int end)
            """);
        w.Open();
        OpenLoop(w, genomeType, workspaces, sized);
        if (f.ConstraintMembers.Length > 0) w.Line($"var result = this.{f.MethodName}({f.ArgumentPrefix}genome{f.Extra.Text});");
        EmitViolation();
        w.Close();
        w.Close();

        if (f.ConstraintMembers.Length == 0) return;
        w.Block($$"""

            /// <summary>Scores and violations of individuals [<paramref name="start"/>, <paramref name="end"/>) with one call of <c>{{f.MethodName}}</c> each. This is what the engine calls.</summary>
            void {{iface}}.Evaluate(global::GA.PopulationStorage population, global::System.Span<double> scores, global::System.Span<double> violations, int start, int end)
            """);
        w.Open();
        OpenLoop(w, genomeType, workspaces, sized);
        EmitScore(w, f, "this");
        EmitViolation();
        w.Close();
        w.Close();

        void EmitViolation()
        {
            w.Line("double total = 0;");
            foreach (string member in f.ConstraintMembers)
                w.Line($"total += __Violation(result.{member});");
            foreach (var c in constraints)
                w.Line($"total += __Violation(this.{c.MethodName}({c.ArgumentPrefix}genome{c.Extra.Text}));");
            w.Line("violations[i] = total;");
        }
    }

    private static void EmitRepair(CodeWriter w, string genomeType, RepairModel r, bool sized, string member = "Repair", string when = "before they are evaluated")
    {
        string iface = $"global::GA.IProblem<{genomeType}>";
        w.Block($$"""

            /// <summary>Calls <c>{{r.MethodName}}</c> on individuals [<paramref name="start"/>, <paramref name="end"/>) {{when}}.</summary>
            void {{iface}}.{{member}}(global::GA.PopulationStorage population, int start, int end, ulong seed, ulong stream)
            """);
        w.Open();
        OpenLoop(w, genomeType, r.Extra.Workspaces, sized);
        if (r.Extra.TakesRng)
        {
            w.Block("""
                // One generator per individual: results don't depend on how chunks are split between threads.
                var rng = new global::GA.Rng(seed, stream, (ulong)i);
                """);
        }
        w.Line($"this.{r.MethodName}({r.ArgumentPrefix}genome{r.Extra.Text});");
        w.Close();
        w.Close();
    }

    private static void EmitInitialize(CodeWriter w, string genomeType, InitializeModel r, bool sized)
    {
        string iface = $"global::GA.IProblem<{genomeType}>";
        w.Block($$"""

            /// <summary>Calls <c>{{r.MethodName}}</c> on individuals [<paramref name="start"/>, <paramref name="end"/>) of the initial population, after they were randomized.</summary>
            void {{iface}}.Initialize(global::GA.PopulationStorage population, int start, int end, ulong seed, ulong stream)
            """);
        w.Open();
        OpenLoop(w, genomeType, [], sized);
        if (r.TakesRng) w.Line("var rng = new global::GA.Rng(seed, stream, (ulong)i);");
        w.Line($"this.{r.MethodName}({r.ArgumentPrefix}genome{(r.TakesIndex ? ", i" : "")}{(r.TakesRng ? ", ref rng" : "")});");
        w.Close();
        w.Close();
    }

    /// <summary>Expression and remarks for <c>CreateOptions()</c>, given the [Options] method that applies (if any).</summary>
    /// <param name="shapeDefaults">For a genome with genes sized at run time: the expression of its shape's recommended options.</param>
    private static (string Expression, string Doc) OptionsCall(OptionsModel? options, string genomeType, string receiver, string? shapeDefaults = null)
    {
        string defaults = shapeDefaults ?? $"{genomeType}.RecommendedOptions";
        string genome = ShortName(genomeType) + (shapeDefaults is null ? "" : ".Shape");
        if (options is null)
            return (defaults,
                $"No <c>[Options]</c> method, so this is <c>{Xml(genome)}.RecommendedOptions</c>, derived from the genome's complexity. " +
                "Add <c>[Options] GaOptions Options(GaOptions defaults) =&gt; defaults with { ... };</c> to change it.");

        string target = options.GenomeType is null ? "<c>[Options]</c>" : $"<c>[Options(typeof({Xml(genome)}))]</c>";
        return options.TakesDefaults
            ? ($"{receiver}.{options.MethodName}({defaults})",
               $"Calls {target} <c>{options.MethodName}(defaults)</c> with <c>{Xml(genome)}.RecommendedOptions</c> as the defaults.")
            : ($"{receiver}.{options.MethodName}()",
               $"Calls {target} <c>{options.MethodName}()</c>; the generated <c>{Xml(genome)}.RecommendedOptions</c> are not used.");
    }
}
