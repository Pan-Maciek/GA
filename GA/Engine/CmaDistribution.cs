namespace GA;

/// <summary>
/// The search distribution of CMA-ES: a normal distribution with mean m, step size σ and covariance C, all in the unit cube
/// of genome coordinates. The formulas and constants are those of Hansen, "The CMA Evolution Strategy: A Tutorial" (2016),
/// including its negative weights for the worse half ("active" CMA).
/// </summary>
internal sealed class CmaDistribution
{
    private const double MaxCondition = 1e14, FlatFitness = 1e-12, SmallestStep = 1e-12, LargestDeviation = 1;

    private readonly int _n;
    private readonly double _expectedLength; // of a standard normal vector
    private readonly double[] _mean, _stepPath, _covariancePath, _scales, _meanStep, _meanNormal, _scratch;
    private readonly double[] _covariance;   // only the lower triangle is kept up to date
    private readonly double[] _axes;         // the eigenvectors of C as rows; _scales are the square roots of its eigenvalues
    private readonly double[] _decomposed;

    // Everything below depends on the population size.
    private int _parents;
    private double[] _weights = [], _rowWeights = [];
    private double _effective, _cumulation, _stepCumulation, _rankOne, _rankMu, _damping, _weightSum;
    private int _decomposeEvery;
    private double[] _normals = [], _steps = [], _points = []; // per individual: z, y = B D z and the point it was evaluated at
    private double[] _history = [];          // the best value of the last generations, a ring buffer
    private int _stagnationLimit;

    private int _generation, _decomposedAt, _improvedAt;
    private double _initialStepSize, _bestValue, _bestViolation;

    public CmaDistribution(int n)
    {
        _n = n;
        _expectedLength = Math.Sqrt(n) * (1 - 1.0 / (4 * n) + 1.0 / (21.0 * n * n));
        _mean = new double[n];
        _stepPath = new double[n];
        _covariancePath = new double[n];
        _scales = new double[n];
        _meanStep = new double[n];
        _meanNormal = new double[n];
        _scratch = new double[n];
        long elements = (long)n * n;
        if (elements > Array.MaxLength) throw new NotSupportedException($"CMA-ES needs a {n} × {n} matrix; use DifferentialEvolution for a genome with this many numbers.");
        _covariance = new double[elements];
        _axes = new double[elements];
        _decomposed = new double[elements];
    }

    public Span<double> Mean => _mean;
    public double StepSize { get; private set; }

    /// <summary>The longest axis of the distribution divided by the shortest.</summary>
    public double AxisRatio { get; private set; }

    /// <summary>Whether further generations would hardly change anything.</summary>
    public bool HasConverged { get; private set; }

    /// <summary>Starts from a sphere around <see cref="Mean"/>, which the caller sets.</summary>
    public void Reset(int population, double stepSize)
    {
        if (population != _weights.Length) SetPopulation(population);
        Array.Clear(_stepPath);
        Array.Clear(_covariancePath);
        Array.Clear(_covariance);
        Array.Clear(_axes);
        Array.Fill(_scales, 1);
        for (int i = 0; i < _n; i++) _covariance[i * _n + i] = _axes[i * _n + i] = 1;
        (StepSize, _initialStepSize, AxisRatio, HasConverged) = (stepSize, stepSize, 1, false);
        (_generation, _decomposedAt, _improvedAt) = (0, 0, 0);
        (_bestValue, _bestViolation) = (double.NegativeInfinity, double.PositiveInfinity);
    }

    private void SetPopulation(int population)
    {
        double n = _n;
        _parents = population / 2;
        _weights = new double[population];
        _rowWeights = new double[population];
        _normals = new double[checked(population * _n)];
        _steps = new double[population * _n];
        _points = new double[population * _n];
        _history = new double[10 + (int)Math.Ceiling(30 * n / population)];
        _stagnationLimit = (int)Math.Min(int.MaxValue, 100 + 100 * Math.Pow(n, 1.5) / population);

        double sum = 0, squares = 0, negativeSum = 0, negativeSquares = 0;
        for (int i = 0; i < population; i++)
        {
            double w = _weights[i] = Math.Log((population + 1) / 2.0) - Math.Log(i + 1);
            if (i < _parents) (sum, squares) = (sum + w, squares + w * w);
            else (negativeSum, negativeSquares) = (negativeSum - w, negativeSquares + w * w);
        }
        double effective = _effective = sum * sum / squares;
        double negativeEffective = negativeSquares > 0 ? negativeSum * negativeSum / negativeSquares : 0;
        _cumulation = (4 + effective / n) / (n + 4 + 2 * effective / n);
        _stepCumulation = (effective + 2) / (n + effective + 5);
        _rankOne = 2 / ((n + 1.3) * (n + 1.3) + effective);
        _rankMu = Math.Min(1 - _rankOne, 2 * (0.25 + effective + 1 / effective - 2) / ((n + 2) * (n + 2) + effective));
        _damping = 1 + 2 * Math.Max(0, Math.Sqrt((effective - 1) / (n + 1)) - 1) + _stepCumulation;
        double negativeScale = Math.Min(1 + _rankOne / _rankMu, Math.Min(
            1 + 2 * negativeEffective / (effective + 2),
            (1 - _rankOne - _rankMu) / (n * _rankMu)));
        _weightSum = 0;
        for (int i = 0; i < population; i++)
        {
            _weights[i] = i < _parents ? _weights[i] / sum : negativeSum > 0 ? _weights[i] * negativeScale / negativeSum : 0;
            _weightSum += _weights[i];
        }
        // An O(n³) decomposition in every generation would dominate; C changes slowly enough to do it less often.
        _decomposeEvery = (int)Math.Clamp(1 / (10 * n * (_rankOne + _rankMu)), 1, int.MaxValue);
    }

    /// <summary>
    /// Draws individual <paramref name="i"/> and returns its point in the unit cube. The distribution itself has no bounds: it
    /// sees a landscape that is mirrored at every side of the cube, so the search can converge on a bound. Thread-safe for different individuals.
    /// </summary>
    public ReadOnlySpan<double> Sample(int i, ref Rng rng)
    {
        int n = _n;
        Span<double> z = _normals.AsSpan(i * n, n), y = _steps.AsSpan(i * n, n), x = _points.AsSpan(i * n, n);
        for (int j = 0; j < n; j++) z[j] = rng.NextGaussian();
        y.Clear();
        for (int j = 0; j < n; j++) VectorMath.AddScaled(y, _axes.AsSpan(j * n, n), _scales[j] * z[j]);
        for (int j = 0; j < n; j++) x[j] = Mirror(_mean[j] + StepSize * y[j]);
        return x;
    }

    internal static double Mirror(double x)
    {
        x = Math.Abs(x) % 2;
        return x > 1 ? 2 - x : x;
    }

    /// <summary>Moves the distribution towards the better individuals. <paramref name="order"/>: their indices, worst first.</summary>
    public void Update(ReadOnlySpan<int> order, ReadOnlySpan<double> scores, ReadOnlySpan<double> violations)
    {
        int n = _n, population = order.Length;
        _generation++;

        // The weighted mean of the better half: y in search space, z in the space of the normal vectors.
        Array.Clear(_meanStep);
        Array.Clear(_meanNormal);
        for (int rank = 0; rank < _parents; rank++)
        {
            int i = order[population - 1 - rank];
            VectorMath.AddScaled(_meanStep, _steps.AsSpan(i * n, n), _weights[rank]);
            VectorMath.AddScaled(_meanNormal, _normals.AsSpan(i * n, n), _weights[rank]);
        }
        VectorMath.AddScaled(_mean, _meanStep, StepSize);

        // The step size grows when successive steps point the same way, and shrinks when they cancel out.
        double cs = _stepCumulation, cc = _cumulation;
        Scale(_stepPath, 1 - cs);
        double stepScale = Math.Sqrt(cs * (2 - cs) * _effective);
        for (int j = 0; j < n; j++) VectorMath.AddScaled(_stepPath, _axes.AsSpan(j * n, n), stepScale * _meanNormal[j]);
        double length = Math.Sqrt(VectorMath.Dot(_stepPath, _stepPath));
        // Stalls the covariance path while the step size is still growing fast.
        bool steady = length / Math.Sqrt(1 - Math.Pow(1 - cs, 2.0 * _generation)) < (1.4 + 2.0 / (n + 1)) * _expectedLength;
        Scale(_covariancePath, 1 - cc);
        if (steady) VectorMath.AddScaled(_covariancePath, _meanStep, Math.Sqrt(cc * (2 - cc) * _effective));

        UpdateCovariance(order, steady);
        StepSize *= Math.Exp(Math.Min(1, cs / _damping * (length / _expectedLength - 1)));

        double largestVariance = 0, largestPath = 0;
        for (int j = 0; j < n; j++)
        {
            largestVariance = Math.Max(largestVariance, _covariance[j * n + j]);
            largestPath = Math.Max(largestPath, Math.Abs(_covariancePath[j]));
        }
        // Beyond the size of the mirrored cube, larger steps make no difference.
        double deviation = Math.Sqrt(largestVariance);
        if (StepSize * deviation > LargestDeviation) StepSize = LargestDeviation / deviation;

        if (_generation - _decomposedAt >= _decomposeEvery && !Decompose()) HasConverged = true;
        CheckConvergence(order, scores, violations, StepSize * Math.Max(deviation, largestPath));
    }

    private void UpdateCovariance(ReadOnlySpan<int> order, bool steady)
    {
        int n = _n, population = order.Length;
        double cc = _cumulation;
        for (int rank = 0; rank < population; rank++)
        {
            double w = _weights[rank] * _rankMu;
            if (w < 0)
            {
                // Negative weights are scaled by the length of the step, which keeps C positive definite.
                var z = _normals.AsSpan(order[population - 1 - rank] * n, n);
                w *= n / Math.Max(VectorMath.Dot(z, z), double.Epsilon);
            }
            _rowWeights[rank] = w;
        }
        double keep = 1 - _rankOne - _rankMu * _weightSum + (steady ? 0 : _rankOne * cc * (2 - cc));
        for (int row = 0; row < n; row++)
        {
            var target = _covariance.AsSpan(row * n, row + 1);
            Scale(target, keep);
            VectorMath.AddScaled(target, _covariancePath.AsSpan(0, row + 1), _rankOne * _covariancePath[row]);
            for (int rank = 0; rank < population; rank++)
            {
                var y = _steps.AsSpan(order[population - 1 - rank] * n, row + 1);
                VectorMath.AddScaled(target, y, _rowWeights[rank] * y[row]);
            }
        }
    }

    /// <summary>Updates the axes and their scales. False, leaving them as they are, when C has become numerically useless.</summary>
    private bool Decompose()
    {
        int n = _n;
        _decomposedAt = _generation;
        for (int row = 0; row < n; row++)
        {
            for (int column = 0; column <= row; column++)
                _decomposed[row * n + column] = _decomposed[column * n + row] = _covariance[row * n + column];
        }
        if (!SymmetricEigen.Decompose(_decomposed, _meanNormal, _scratch, n)) return false; // _meanNormal is free by now
        double smallest = double.PositiveInfinity, largest = 0;
        for (int j = 0; j < n; j++)
        {
            smallest = Math.Min(smallest, _meanNormal[j]);
            largest = Math.Max(largest, _meanNormal[j]);
        }
        if (!(smallest > 0) || largest > MaxCondition * smallest) return false;
        for (int j = 0; j < n; j++) _scales[j] = Math.Sqrt(_meanNormal[j]);
        Array.Copy(_decomposed, _axes, _axes.Length);
        AxisRatio = Math.Sqrt(largest / smallest);
        return true;
    }

    private void CheckConvergence(ReadOnlySpan<int> order, ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, double largestStep)
    {
        int best = order[^1], worst = order[0];
        // As long as nothing is feasible, progress is a smaller violation.
        bool feasible = violations[best] == 0;
        double value = feasible ? scores[best] : -violations[best];
        _history[_generation % _history.Length] = value;
        if (SelectionMath.IsBetterPair(scores[best], violations[best], _bestValue, _bestViolation))
            (_bestValue, _bestViolation, _improvedAt) = (scores[best], violations[best], _generation);

        if (largestStep < SmallestStep * _initialStepSize || _generation - _improvedAt > _stagnationLimit) HasConverged = true;
        if (_generation < _history.Length || violations[best] != violations[worst]) return;
        double low = Math.Min(scores[worst], scores[best]), high = scores[best];
        if (!feasible) low = high = value;
        foreach (double v in _history) (low, high) = (Math.Min(low, v), Math.Max(high, v));
        if (high - low < FlatFitness) HasConverged = true; // false for infinite scores
    }

    private static void Scale(Span<double> values, double factor)
    {
        for (int i = 0; i < values.Length; i++) values[i] *= factor;
    }
}
