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
        (List<ConstraintModel> Constraints, RepairModel? Repair, RepairModel? Random, InitializeModel? Initialize,
            ProblemMutationModel? Mutation, ProblemCrossoverModel? Crossover) For(FitnessModel f) => (
            model.Constraints.Where(c => c.GenomeType == f.GenomeType).ToList(),
            model.Repairs.FirstOrDefault(r => r.GenomeType == f.GenomeType),
            model.Randomizers.FirstOrDefault(r => r.GenomeType == f.GenomeType),
            model.Initializers.FirstOrDefault(r => r.GenomeType == f.GenomeType),
            model.Mutations.FirstOrDefault(m => m.GenomeType == f.GenomeType),
            model.Crossovers.FirstOrDefault(c => c.GenomeType == f.GenomeType));

        w.Line("// -----------------------------------------------------------------------------");
        w.Line($"// Problem {model.Name} evaluates:");
        foreach (var f in model.Fitness)
        {
            string genome = ShortName(f.GenomeType!);
            if (f.IsMultiObjective)
            {
                string objList = string.Join(", ", f.Objectives.Select(o => $"{o.DisplayName} ({(o.Minimize ? "minimized" : "maximized")})"));
                w.Line($"//   {genome,-24} with {f.MethodName}({f.ArgumentPrefix}{genome}) -> {objList}");
            }
            else
            {
                w.Line($"//   {genome,-24} with {f.MethodName}({f.ArgumentPrefix}{genome}){(f.FitnessMember is null ? "" : "." + f.FitnessMember)}, {(f.Minimize ? "minimized" : "maximized")}");
                if (f.HasDescriptors)
                {
                    string descList = string.Join(", ", f.Descriptors.Select(d => $"{d.DisplayName} [{Number(d.Min)}, {Number(d.Max)}] ({d.Bins} bins)"));
                    w.Line($"//   {"",-24}   descriptors: {descList}");
                }
            }
            var (ownConstraints, repair, random, init, mutation, crossover) = For(f);
            var constraints = f.ConstraintMembers.Select(c => $"{f.MethodName}.{c}").Concat(ownConstraints.Select(c => c.MethodName)).ToList();
            if (constraints.Count > 0)
                w.Line($"//   {"",-24}   subject to {string.Join(", ", constraints)} (Deb's feasibility rules)");
            if (crossover is not null)
                w.Line($"//   {"",-24}   crossed by {crossover.MethodName}()");
            if (mutation is not null)
                w.Line($"//   {"",-24}   mutated by {mutation.MethodName}() ({(mutation.Replace ? "replaces" : "after")} genome mutation)");
            if (repair is not null)
                w.Line($"//   {"",-24}   repaired by {repair.MethodName}() before evaluation");
            if (random is not null)
                w.Line($"//   {"",-24}   initial population created by {random.MethodName}()");
            if (init is not null)
                w.Line($"//   {"",-24}   initial population seeded by {init.MethodName}()");
        }
        w.Block("""
            //
            // The engine calls Evaluate once per chunk of individuals; the loop below calls the
            // evaluation method directly (no virtual call per individual). Chunks are evaluated
            // in parallel, so evaluation methods must be safe to run concurrently.
            // -----------------------------------------------------------------------------
            """);
        w.Line(GeneratedCode);
        string interfaces = string.Join(", ", model.Fitness.Select(f => DeclaredProblemInterface(f)));
        w.Line(model.Fitness.Length == 0 ? $"partial class {model.Name}" : $"partial class {model.Name} : {interfaces}");
        w.Open();
        for (int fi = 0; fi < model.Fitness.Length; fi++)
        {
            var f = model.Fitness[fi];
            if (fi > 0) w.Line();
            string iface = BaseProblemInterface(f);
            string signature = $"{f.MethodName}({ShortName(f.GenomeType!)})";
            var options = model.Options.FirstOrDefault(o => o.GenomeType == f.GenomeType)
                ?? model.Options.FirstOrDefault(o => o.GenomeType is null);
            var shape = model.Shapes.FirstOrDefault(x => x.GenomeType == f.GenomeType);
            bool sized = shape is not null;
            string? shapeDefaults = shape is null ? null
                : shape.MethodName is { } method ? $"this.{method}().RecommendedOptions"
                : $"(({iface})this).CreateShape()!.RecommendedOptions";
            var (expr, doc) = OptionsCall(options, f.GenomeType!, receiver: "this", shapeDefaults);
            var (constraints, repair, randomize, initialize, mutation, crossover) = For(f);
            if (f.IsMultiObjective)
                EmitMultiObjectiveMembers(w, f.GenomeType!, f, fi, signature, expr, doc, sized);
            else
                EmitProblemMembers(w, f.GenomeType!, f, receiver: "this", signature, expr, doc, explicitInterface: true, sized);
            if (f.HasDescriptors)
                EmitQualityDiversityMembers(w, f.GenomeType!, f, fi, signature, constraints, sized);
            if (shape is not null) EmitCreateShape(w, iface, f.GenomeType!, shape.MethodName);
            EmitConstraintMembers(w, iface, f.GenomeType!, f, constraints, sized);
            if (repair is not null)
                EmitRepair(w, iface, f.GenomeType!, repair, sized);
            if (initialize is not null)
                EmitInitialize(w, iface, f.GenomeType!, initialize, sized);
            if (randomize is not null)
                EmitRepair(w, iface, f.GenomeType!, randomize, sized, "Randomize", "of the initial population, instead of the genome's own Randomize");
            if (mutation is not null)
                EmitProblemMutation(w, iface, f.GenomeType!, mutation, sized);
            if (crossover is not null)
                EmitProblemCrossover(w, iface, f.GenomeType!, crossover, sized);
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

    private static string DeclaredProblemInterface(FitnessModel f) =>
        f.IsMultiObjective ? $"global::GA.IMultiObjectiveProblem<{f.GenomeType}>"
        : f.HasDescriptors ? $"global::GA.IQualityDiversityProblem<{f.GenomeType}>"
        : $"global::GA.IProblem<{f.GenomeType}>";

    /// <summary>The interface that declares Goal, CreateOptions, CreateShape, HasConstraints, Repair, Initialize and Randomize.</summary>
    private static string BaseProblemInterface(FitnessModel f) =>
        f.IsMultiObjective ? $"global::GA.IMultiObjectiveProblem<{f.GenomeType}>" : $"global::GA.IProblem<{f.GenomeType}>";

    /// <summary>Emits DescriptorCount, Descriptors and the fused QD Evaluate loop of <c>IQualityDiversityProblem&lt;TGenome&gt;</c>.</summary>
    private static void EmitQualityDiversityMembers(
        CodeWriter w, string genomeType, FitnessModel f, int index, string signature,
        List<ConstraintModel> constraints, bool sized)
    {
        string iface = $"global::GA.IQualityDiversityProblem<{genomeType}>";
        string field = $"__Descriptors_{index}";
        string axesInit = string.Join(", ", f.Descriptors.Select(d =>
            $"new global::GA.DescriptorAxis(\"{EscapeString(d.DisplayName)}\", {Literal(d.Min, "double")}, {Literal(d.Max, "double")}, {d.Bins.ToString(CultureInfo.InvariantCulture)})"));
        bool hasConstraints = constraints.Count > 0 || f.ConstraintMembers.Length > 0;
        var workspaces = f.Extra.Workspaces.Concat(constraints.SelectMany(c => c.Extra.Workspaces)).ToList();

        w.Block($$"""

            private static readonly global::GA.DescriptorAxis[] {{field}} = [{{axesInit}}];

            /// <summary>Number of <c>[Descriptor]</c> members returned by <c>{{Xml(signature)}}</c>.</summary>
            int {{iface}}.DescriptorCount => {{f.Descriptors.Length}};

            /// <summary>Grid axes of the <c>[Descriptor]</c> members returned by <c>{{Xml(signature)}}</c>.</summary>
            global::System.ReadOnlySpan<global::GA.DescriptorAxis> {{iface}}.Descriptors => {{field}};

            /// <summary>Scores, descriptors and violations of individuals [<paramref name="start"/>, <paramref name="end"/>) with one call of <c>{{Xml(signature)}}</c> each.</summary>
            void {{iface}}.Evaluate(global::GA.PopulationStorage population, global::System.Span<double> scores, global::System.Span<double> descriptors, global::System.Span<double> violations, int start, int end)
            """);
        w.Open();
        OpenLoop(w, genomeType, workspaces, sized, scoreSpan: "scores", violationSpan: hasConstraints ? "violations" : null, rowSpan: ("descriptors", f.Descriptors.Length));
        EmitScore(w, f, "this", "__scores[__k]");
        w.Line($"int descRow = __k * {f.Descriptors.Length};");
        for (int d = 0; d < f.Descriptors.Length; d++)
            w.Line($"__descriptors[descRow + {d}] = (double)result.{f.Descriptors[d].MemberName};");
        if (hasConstraints)
        {
            w.Line("double total = 0;");
            foreach (string member in f.ConstraintMembers)
                w.Line($"total += __Violation(result.{member});");
            foreach (var c in constraints)
                w.Line($"total += __Violation(this.{c.MethodName}({c.ArgumentPrefix}genome{c.Extra.Text}));");
            w.Line("__violations[__k] = total;");
        }
        w.Close();
        w.Close();
    }

    /// <summary>Emits ObjectiveCount, Goals, ObjectiveNames, CreateOptions and the batched Evaluate loop of <c>IMultiObjectiveProblem&lt;TGenome&gt;</c>.</summary>
    private static void EmitMultiObjectiveMembers(
        CodeWriter w, string genomeType, FitnessModel f, int index, string signature,
        string optionsExpression, string optionsDoc, bool sized)
    {
        string iface = $"global::GA.IMultiObjectiveProblem<{genomeType}>";
        string goalsField = $"__Goals_{index}";
        string namesField = $"__ObjectiveNames_{index}";
        string goalsInit = string.Join(", ", f.Objectives.Select(o => $"global::GA.Goal.{(o.Minimize ? "Minimize" : "Maximize")}"));
        string namesInit = string.Join(", ", f.Objectives.Select(o => $"\"{EscapeString(o.DisplayName)}\""));

        w.Block($$"""
            private static readonly global::GA.Goal[] {{goalsField}} = [{{goalsInit}}];
            private static readonly string[] {{namesField}} = [{{namesInit}}];

            /// <summary>Number of <c>[Objective]</c> members returned by <c>{{Xml(signature)}}</c>.</summary>
            int {{iface}}.ObjectiveCount => {{f.Objectives.Length}};

            /// <summary>Optimisation directions of the <c>[Objective]</c> members returned by <c>{{Xml(signature)}}</c>.</summary>
            global::System.ReadOnlySpan<global::GA.Goal> {{iface}}.Goals => {{goalsField}};

            /// <summary>Names of the <c>[Objective]</c> members returned by <c>{{Xml(signature)}}</c>.</summary>
            global::System.ReadOnlySpan<string> {{iface}}.ObjectiveNames => {{namesField}};

            /// <summary>GA parameters used when none are passed to the engine.</summary>
            /// <remarks>{{optionsDoc}}</remarks>
            global::GA.GaOptions {{iface}}.CreateOptions() => {{optionsExpression}};

            /// <summary>Scores individuals [<paramref name="start"/>, <paramref name="end"/>) with <c>{{Xml(signature)}}</c>.</summary>
            /// <remarks>
            /// Objective scores are stored row-major at <c>scores[i * {{f.Objectives.Length}} + m]</c> in canonical
            /// (higher is better) form; NaN is mapped to negative infinity.
            /// </remarks>
            void {{iface}}.Evaluate(global::GA.PopulationStorage population, global::System.Span<double> scores, int start, int end)
            """);
        w.Open();
        OpenLoop(w, genomeType, f.Extra.Workspaces, sized, rowSpan: ("scores", f.Objectives.Length));
        w.Line("// The genome is a view over the population storage: nothing is copied.");
        EmitMultiScores(w, f);
        w.Close();
        w.Close();
    }

    private static void EmitMultiScores(CodeWriter w, FitnessModel f)
    {
        w.Line($"var result = this.{f.MethodName}({f.ArgumentPrefix}genome{f.Extra.Text});");
        w.Line($"int row = __k * {f.Objectives.Length};");
        for (int m = 0; m < f.Objectives.Length; m++)
        {
            var o = f.Objectives[m];
            string value = o.Minimize ? $"-(double)result.{o.MemberName}" : $"(double)result.{o.MemberName}";
            w.Line($"double obj{m} = {value};");
            w.Line($"__scores[row + {m}] = double.IsNaN(obj{m}) ? double.NegativeInfinity : obj{m};");
        }
    }

    private static string EscapeString(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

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
        OpenLoop(w, genomeType, f.Extra.Workspaces, sized, scoreSpan: "scores");
        w.Line("// The genome is a view over the population storage: nothing is copied.");
        EmitScore(w, f, receiver, "__scores[__k]");
        w.Close();
        w.Close();
    }

    /// <summary>Emits the loop over a chunk; workspaces and sliced output spans are prepared once, before it.</summary>
    /// <param name="sized">The genome has genes sized at run time: the stride and the shape of the views come from the population.</param>
    private static void OpenLoop(
        CodeWriter w, string genomeType, IEnumerable<string> workspaces, bool sized,
        string? scoreSpan = null, string? violationSpan = null, (string Name, int Stride)? rowSpan = null,
        bool indexed = false)
    {
        w.Line($"ref byte __record = ref population.RecordRange<{genomeType}>(start, end);");
        w.Line("int __count = end - start;");
        w.Line("if (__count == 0) return;");
        foreach (string workspace in workspaces.Distinct())
            w.Line($"var {WorkspaceModel.Local(workspace)} = this.{WorkspaceModel.Property(workspace)};");
        if (scoreSpan is not null) w.Line($"var __{scoreSpan} = {scoreSpan}.Slice(start, __count);");
        if (violationSpan is not null) w.Line($"var __{violationSpan} = {violationSpan}.Slice(start, __count);");
        if (rowSpan is { } row) w.Line($"var __{row.Name} = {row.Name}.Slice(start * {row.Stride}, __count * {row.Stride});");
        if (sized)
        {
            w.Line("// The records are laid out by the population's shape, which every view carries.");
            w.Line("var __shape = population.Shape;");
            w.Line("int __stride = population.RecordSize;");
        }
        string strideExpr = sized ? "__stride" : $"{genomeType}.RecordSize";
        if (indexed)
            w.Line($"for (int i = start; i < end; i++, __record = ref {Unsafe}.Add(ref __record, {strideExpr}))");
        else
            w.Line($"for (int __k = 0; __k < __count; __k++, __record = ref {Unsafe}.Add(ref __record, {strideExpr}))");
        w.Open();
        w.Line(sized ? $"var genome = {genomeType}.Create(ref __record, __shape);" : $"var genome = {genomeType}.Create(ref __record);");
    }

    /// <summary>CreateShape of a genome with genes sized at run time: calls the [Shape] method, or throws when there is none (GA062).</summary>
    private static void EmitCreateShape(CodeWriter w, string iface, string genomeType, string? method)
    {
        string genome = ShortName(genomeType);
        w.Line();
        if (method is null)
        {
            w.Line("/// <remarks>The problem has no valid <c>[Shape]</c> method for this genome (see the GA diagnostics); this throws.</remarks>");
            w.Line($"global::GA.GenomeShape? {iface}.CreateShape() => throw new global::System.InvalidOperationException(\"{genome} has genes sized at run time, but the problem has no [Shape] method for it.\");");
            return;
        }
        w.Line($"/// <summary>The lengths of the genes of <c>{Xml(genome)}</c> that are sized at run time, from <c>[Shape]</c> <c>{method}()</c>.</summary>");
        w.Line($"global::GA.GenomeShape? {iface}.CreateShape() => this.{method}();");
    }

    /// <summary>Calls the [Fitness] or [Evaluate] method (whose <c>result</c> stays in scope) and stores the canonical score.</summary>
    private static void EmitScore(CodeWriter w, FitnessModel f, string? receiver, string target = "scores[i]")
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
        w.Line($"{target} = double.IsNaN(score) ? double.NegativeInfinity : score;");
    }

    /// <summary>The thread's object of a [Workspace] method.</summary>
    private static void EmitWorkspace(CodeWriter w, WorkspaceModel workspace)
    {
        string type = $"global::System.Threading.ThreadLocal<{workspace.Type}>";
        string property = WorkspaceModel.Property(workspace.MethodName), field = property + "_threads", init = property + "_Init";
        w.Block($$"""

            private {{type}}? {{field}};

            /// <summary>The object that <c>{{workspace.MethodName}}()</c> created for this thread and problem; created when first needed.</summary>
            private {{workspace.Type}} {{property}}
                => (global::System.Threading.Volatile.Read(ref {{field}}) ?? {{init}}()).Value!;

            [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            private {{type}} {{init}}()
            {
                var created = new {{type}}({{Escaped(workspace.MethodName)}});
                var existing = global::System.Threading.Interlocked.CompareExchange(ref {{field}}, created, null);
                if (existing is null) return created;
                created.Dispose();
                return existing;
            }
            """);
    }

    /// <summary>HasConstraints and the batched EvaluateConstraints loop, summing every [Constraint] method of the genome.</summary>
    /// <remarks>Also emits a fused Evaluate(scores, violations) pass so records stay hot in cache.</remarks>
    private static void EmitConstraintMembers(CodeWriter w, string iface, string genomeType, FitnessModel f, List<ConstraintModel> constraints, bool sized)
    {
        if (constraints.Count == 0 && f.ConstraintMembers.Length == 0) return;
        string names = string.Join(", ", f.ConstraintMembers.Select(c => $"<c>{f.MethodName}().{c}</c>").Concat(constraints.Select(c => $"<c>{c.MethodName}</c>")));
        var constraintWorkspaces = constraints.SelectMany(c => c.Extra.Workspaces).ToList();
        if (f.ConstraintMembers.Length > 0) constraintWorkspaces.InsertRange(0, f.Extra.Workspaces);
        var fusedWorkspaces = f.Extra.Workspaces.Concat(constraints.SelectMany(c => c.Extra.Workspaces)).ToList();

        w.Block($$"""

            /// <summary>True: violations come from {{names}}.</summary>
            bool {{iface}}.HasConstraints => true;

            /// <summary>Sums the violations of {{names}} for individuals [<paramref name="start"/>, <paramref name="end"/>).</summary>
            /// <remarks>
            /// Each value &lt;= 0 counts as satisfied (0) and NaN as infinitely violated. The engine ranks genomes by
            /// total violation first and objectives/fitness second, so feasible genomes always beat infeasible ones.
            /// </remarks>
            void {{iface}}.EvaluateConstraints(global::GA.PopulationStorage population, global::System.Span<double> violations, int start, int end)
            """);
        w.Open();
        OpenLoop(w, genomeType, constraintWorkspaces, sized, violationSpan: "violations");
        if (f.ConstraintMembers.Length > 0) w.Line($"var result = this.{f.MethodName}({f.ArgumentPrefix}genome{f.Extra.Text});");
        EmitViolation();
        w.Close();
        w.Close();

        w.Block($$"""

            /// <summary>Scores and violations of individuals [<paramref name="start"/>, <paramref name="end"/>) in one pass over each record. This is what the engine calls.</summary>
            void {{iface}}.Evaluate(global::GA.PopulationStorage population, global::System.Span<double> scores, global::System.Span<double> violations, int start, int end)
            """);
        w.Open();
        if (f.IsMultiObjective)
        {
            OpenLoop(w, genomeType, fusedWorkspaces, sized, violationSpan: "violations", rowSpan: ("scores", f.Objectives.Length));
            EmitMultiScores(w, f);
        }
        else
        {
            OpenLoop(w, genomeType, fusedWorkspaces, sized, scoreSpan: "scores", violationSpan: "violations");
            EmitScore(w, f, "this", "__scores[__k]");
        }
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
            w.Line("__violations[__k] = total;");
        }
    }

    private static void EmitRepair(CodeWriter w, string iface, string genomeType, RepairModel r, bool sized, string member = "Repair", string when = "before they are evaluated")
    {
        w.Block($$"""

            /// <summary>Calls <c>{{r.MethodName}}</c> on individuals [<paramref name="start"/>, <paramref name="end"/>) {{when}}.</summary>
            void {{iface}}.{{member}}(global::GA.PopulationStorage population, int start, int end, ulong seed, ulong stream)
            """);
        w.Open();
        if (r.Extra.TakesRng) w.Line("ulong __streamKey = global::GA.Rng.StreamKey(seed, stream);");
        OpenLoop(w, genomeType, r.Extra.Workspaces, sized, indexed: r.Extra.TakesRng);
        if (r.Extra.TakesRng)
        {
            w.Block("""
                // One generator per individual: results don't depend on how chunks are split between threads.
                var rng = global::GA.Rng.FromStreamKey(__streamKey, (ulong)i);
                """);
        }
        w.Line($"this.{r.MethodName}({r.ArgumentPrefix}genome{r.Extra.Text});");
        w.Close();
        w.Close();
    }

    private static void EmitInitialize(CodeWriter w, string iface, string genomeType, InitializeModel r, bool sized)
    {
        w.Block($$"""

            /// <summary>Calls <c>{{r.MethodName}}</c> on individuals [<paramref name="start"/>, <paramref name="end"/>) of the initial population, after they were randomized.</summary>
            void {{iface}}.Initialize(global::GA.PopulationStorage population, int start, int end, ulong seed, ulong stream)
            """);
        w.Open();
        if (r.TakesRng) w.Line("ulong __streamKey = global::GA.Rng.StreamKey(seed, stream);");
        OpenLoop(w, genomeType, [], sized, indexed: r.TakesIndex || r.TakesRng);
        if (r.TakesRng) w.Line("var rng = global::GA.Rng.FromStreamKey(__streamKey, (ulong)i);");
        w.Line($"this.{r.MethodName}({r.ArgumentPrefix}genome{(r.TakesIndex ? ", i" : "")}{(r.TakesRng ? ", ref rng" : "")});");
        w.Close();
        w.Close();
    }

    private static void EmitProblemMutation(CodeWriter w, string iface, string genomeType, ProblemMutationModel m, bool sized)
    {
        w.Block($$"""

            /// <summary>True: problem-aware mutation <c>{{m.MethodName}}</c> runs on every newly bred child.</summary>
            bool {{iface}}.HasProblemMutation => true;
            """);
        if (m.Replace)
        {
            w.Block($$"""

                /// <summary>True: <c>{{m.MethodName}}</c> replaces the genome's generated <c>Mutate</c>.</summary>
                bool {{iface}}.ReplaceGenomeMutation => true;
                """);
        }
        w.Block($$"""

            /// <summary>Calls <c>{{m.MethodName}}</c> on newly bred individuals [<paramref name="start"/>, <paramref name="end"/>) before repair and evaluation.</summary>
            void {{iface}}.Mutate(global::GA.PopulationStorage population, int start, int end, float rate, ulong seed, ulong stream)
            """);
        w.Open();
        if (m.Extra.TakesRng) w.Line("ulong __streamKey = global::GA.Rng.StreamKey(seed, stream);");
        OpenLoop(w, genomeType, m.Extra.Workspaces, sized, indexed: m.Extra.TakesRng);
        if (m.Extra.TakesRng) w.Line("var rng = global::GA.Rng.FromStreamKey(__streamKey, (ulong)i);");
        w.Line($"this.{m.MethodName}({m.ArgumentPrefix}genome{m.Extra.Text});");
        w.Close();
        w.Close();
    }

    private static void EmitProblemCrossover(CodeWriter w, string iface, string genomeType, ProblemCrossoverModel c, bool sized)
    {
        w.Block($$"""

            /// <summary>True: problem-aware crossover <c>{{c.MethodName}}</c> replaces the genome's generated <c>Crossover</c>.</summary>
            bool {{iface}}.HasProblemCrossover => true;

            /// <summary>Calls <c>{{c.MethodName}}</c> on parents (<paramref name="parentA"/>, <paramref name="parentB"/>) writing into <paramref name="childIndex"/>.</summary>
            void {{iface}}.Crossover(global::GA.PopulationStorage parents, int parentA, int parentB, global::GA.PopulationStorage children, int childIndex, ref global::GA.Rng rng)
            """);
        w.Open();
        foreach (string workspace in c.Extra.Workspaces.Distinct())
            w.Line($"var {WorkspaceModel.Local(workspace)} = this.{WorkspaceModel.Property(workspace)};");
        w.Line($"var a = parents.View<{genomeType}>(parentA);");
        w.Line($"var b = parents.View<{genomeType}>(parentB);");
        w.Line($"var child = children.View<{genomeType}>(childIndex);");
        w.Line($"this.{c.MethodName}({c.PrefixA}a, {c.PrefixB}b, {c.PrefixChild}child{c.Extra.Text});");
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
