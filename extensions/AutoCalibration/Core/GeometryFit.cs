// SPDX-License-Identifier: GPL-3.0-or-later
// Constant-pitch phase model and ladder fitting adapted from disc-probe and Discratcher.
using DiscImageStudio.Core;

namespace DiscImageStudio.AutoCalibration;

internal readonly record struct GeometrySample(uint Sector, double Arc, double Angle, double Sigma);

internal sealed class ConstantFit(double inner, double pitch, double offset, double reference, double[,] information)
{
    internal double Inner { get; } = inner;
    internal double Pitch { get; } = pitch;
    internal double Offset { get; } = offset;
    internal double RadiusAt(double arc) => Math.Sqrt(Inner * Inner + Pitch * arc / Math.PI);
    internal double Predict(double arc) => Phase(arc, Inner, Pitch) - Phase(reference, Inner, Pitch) + Offset;

    internal double PredictionUncertainty(double arc)
    {
        double[] gradient = Gradient(arc, reference, 1);
        return LeastSquares.TrySolve(information, gradient, 0, out double[] covariance)
            ? Math.Sqrt(Math.Max(0, Dot(covariance, gradient)))
            : double.PositiveInfinity;
    }

    internal double SpanVarianceReduction(double arc, double low, double high, double measurementSigma)
    {
        double[] gradient = Gradient(arc, reference, 1);
        if (!LeastSquares.TrySolve(information, gradient, 0, out double[] covariance)) return 0;
        double projection = Dot(covariance, Gradient(high, low, 0));
        return projection * projection / (measurementSigma * measurementSigma + Math.Max(0, Dot(covariance, gradient)));
    }

    private double[] Gradient(double arc, double anchor, int offsetGradient)
    {
        var (inner, pitch) = Derivatives(arc);
        var (anchorInner, anchorPitch) = Derivatives(anchor);
        return [0.5 * (inner - anchorInner), 0.00005 * (pitch - anchorPitch), offsetGradient];

        (double, double) Derivatives(double length)
        {
            double radius = RadiusAt(length), phase = Phase(length, Inner, Pitch);
            return (-phase / radius, -phase * length / (2 * Math.PI * radius * (radius + Inner)));
        }
    }

    private static double Dot(double[] first, double[] second) => first.Zip(second, (a, b) => a * b).Sum();

    // (r - ri)/p, rationalized to avoid subtracting nearly equal inner radii.
    internal static double Phase(double arc, double inner, double pitch)
        => 360 * arc / (Math.PI * (Math.Sqrt(inner * inner + pitch * arc / Math.PI) + inner));
}

internal sealed class GeometryCandidate(DvdTrackGeometry geometry, double offset, double reference,
    double c1, double c2, double c3)
{
    internal DvdTrackGeometry Geometry { get; } = geometry;
    internal double Linear { get; } = c1;
    internal double Quadratic { get; } = c2;
    internal double Cubic { get; } = c3;
    internal double Predict(double arc) => offset + ToDegrees(
        Geometry.AngleAtArcLength(arc) - Geometry.AngleAtArcLength(reference));
    internal double Rms(IReadOnlyList<GeometrySample> points) =>
        Math.Sqrt(points.Average(point => Math.Pow(Predict(point.Arc) - point.Angle, 2)));
    internal static double ToDegrees(double radians) => radians * 180 / Math.PI;
}

internal static class GeometryFit
{
    internal static ConstantFit Constant(IReadOnlyList<GeometrySample> points, TimedDiscLayout layout,
        double reference, ConstantFit? previous, bool regularize)
    {
        double initialRadius = layout.NominalInnerRadius;
        double initialPitch = layout.NominalPitch;
        const double radiusScale = 0.5, pitchScale = 0.00005;
        double[] start =
        [
            ((previous?.Inner ?? initialRadius) - initialRadius) / radiusScale,
            ((previous?.Pitch ?? initialPitch) - initialPitch) / pitchScale,
            previous?.Offset ?? 0,
        ];
        (double[] parameters, double[,] information) = LeastSquares.Fit(start, Residuals, 28);
        return new(initialRadius + radiusScale * parameters[0], initialPitch + pitchScale * parameters[1],
            parameters[2], reference, information);

        double[]? Residuals(double[] values)
        {
            double inner = initialRadius + radiusScale * values[0];
            double pitch = initialPitch + pitchScale * values[1];
            if (inner is < 20 or > 29 || pitch is < 0.00055 or > 0.002) return null;
            double phase = ConstantFit.Phase(reference, inner, pitch);
            double[] residuals = new double[points.Count + (regularize ? 2 : 0)];
            for (int index = 0; index < points.Count; index++)
            {
                GeometrySample point = points[index];
                residuals[index] = (ConstantFit.Phase(point.Arc, inner, pitch) - phase + values[2] - point.Angle)
                    / point.Sigma;
            }
            if (regularize)
            {
                residuals[^2] = values[0];
                residuals[^1] = values[1];
            }
            return residuals;
        }
    }

    internal static GeometryCandidate Fit(IReadOnlyList<GeometrySample> samples, TimedDiscLayout layout,
        double reference, ConstantFit constant, int degree)
    {
        double length = layout.Sectors * layout.MillimetresPerSector;
        double outer = constant.RadiusAt(length);
        double inner = constant.Inner;
        double[] start = new double[3 + degree];
        start[2] = constant.Offset;
        (double[] parameters, _) = LeastSquares.Fit(start, Residuals, 36);
        return Create(parameters) ?? throw new TimingCalibrationException("InvalidGeometry");

        GeometryCandidate? Create(double[] values)
        {
            double ri = inner + values[0] * 0.02;
            double ro = outer + values[1] * 0.02;
            if (ri is < 21 or > 29 || ro <= ri + 2 || ro > 61) return null;
            double c1 = degree >= 1 ? values[3] * 0.001 : 0;
            double c2 = degree >= 2 ? values[4] * 0.001 : 0;
            double c3 = degree >= 3 ? values[5] * 0.001 : 0;
            if (Math.Abs(c1) + Math.Abs(c2) + Math.Abs(c3) > 0.1) return null;
            var geometry = DvdTrackGeometry.Create(ri, ro, length, c1, c2, c3);
            return new(geometry, values[2], reference, c1, c2, c3);
        }

        double[]? Residuals(double[] values)
        {
            GeometryCandidate? model = Create(values);
            if (model is null) return null;
            double[] residuals = new double[samples.Count + degree];
            double anchor = model.Geometry.AngleAtArcLength(reference);
            for (int index = 0; index < samples.Count; index++)
            {
                GeometrySample point = samples[index];
                double angle = GeometryCandidate.ToDegrees(model.Geometry.AngleAtArcLength(point.Arc) - anchor) + values[2];
                residuals[index] = (angle - point.Angle) / point.Sigma;
            }
            // Mild shape regularization stops weak edge measurements magnifying
            // extrapolation. Holdout reads select the degree after this fit.
            for (int coefficient = 0; coefficient < degree; coefficient++)
                residuals[samples.Count + coefficient] = values[3 + coefficient] * 0.15;
            return residuals;
        }
    }
}

internal static class LeastSquares
{
    internal static (double[] Parameters, double[,] Information) Fit(double[] initial,
        Func<double[], double[]?> evaluate, int iterations)
    {
        double[] parameters = initial;
        double[] residuals = evaluate(parameters) ?? throw new TimingCalibrationException("InvalidGeometry");
        double cost = SquaredNorm(residuals);
        double damping = 0.001;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            (double[,] information, double[] gradient) = Differentiate(parameters, residuals, evaluate);
            if (!TrySolve(information, gradient, damping, out double[] correction)) break;
            double[] proposal = parameters.Zip(correction, (value, delta) => value - delta).ToArray();
            double[]? next = evaluate(proposal);
            double nextCost = next is null ? double.PositiveInfinity : SquaredNorm(next);
            if (next is null || nextCost >= cost)
            {
                damping *= 8;
                if (damping > 1e10) break;
                continue;
            }

            parameters = proposal;
            residuals = next;
            double improvement = cost - nextCost;
            cost = nextCost;
            damping = Math.Max(1e-12, damping / 4);
            if (improvement < 1e-9 * (1 + cost)) break;
        }
        return (parameters, Differentiate(parameters, residuals, evaluate).Information);
    }

    private static double SquaredNorm(double[] vector) => vector.Sum(value => value * value);

    private static (double[,] Information, double[] Gradient) Differentiate(double[] parameters,
        double[] residuals, Func<double[], double[]?> evaluate)
    {
        const double h = 0.0001;
        int dimensions = parameters.Length;
        var columns = new double[dimensions][];
        for (int column = 0; column < dimensions; column++)
        {
            double[] trial = (double[])parameters.Clone();
            trial[column] += h;
            double[]? upper = evaluate(trial);
            trial[column] -= 2 * h;
            double[]? lower = evaluate(trial);
            columns[column] = residuals.Select((center, row) => upper is not null && lower is not null
                ? (upper[row] - lower[row]) / (2 * h)
                : upper is not null ? (upper[row] - center) / h
                : lower is not null ? (center - lower[row]) / h : 0).ToArray();
        }

        var information = new double[dimensions, dimensions];
        var gradient = new double[dimensions];
        for (int column = 0; column < dimensions; column++)
        {
            gradient[column] = Dot(columns[column], residuals);
            for (int other = 0; other <= column; other++)
                information[column, other] = information[other, column] = Dot(columns[column], columns[other]);
        }
        return (information, gradient);
    }

    private static double Dot(double[] left, double[] right)
    {
        double sum = 0;
        for (int index = 0; index < left.Length; index++) sum += left[index] * right[index];
        return sum;
    }

    internal static bool TrySolve(double[,] information, double[] rhs, double damping, out double[] solution)
    {
        int count = rhs.Length;
        var matrix = (double[,])information.Clone();
        solution = (double[])rhs.Clone();
        for (int index = 0; index < count; index++)
            matrix[index, index] += damping * Math.Max(1, matrix[index, index]);
        for (int column = 0; column < count; column++)
        {
            int pivot = column;
            for (int row = column + 1; row < count; row++)
                if (Math.Abs(matrix[row, column]) > Math.Abs(matrix[pivot, column])) pivot = row;
            if (!double.IsFinite(matrix[pivot, column]) || Math.Abs(matrix[pivot, column]) < 1e-11) return false;
            for (int cell = column; cell < count; cell++)
                (matrix[column, cell], matrix[pivot, cell]) = (matrix[pivot, cell], matrix[column, cell]);
            (solution[column], solution[pivot]) = (solution[pivot], solution[column]);
            for (int row = column + 1; row < count; row++)
            {
                double ratio = matrix[row, column] / matrix[column, column];
                for (int cell = column + 1; cell < count; cell++)
                    matrix[row, cell] -= ratio * matrix[column, cell];
                solution[row] -= ratio * solution[column];
            }
        }
        for (int row = count - 1; row >= 0; row--)
        {
            for (int cell = row + 1; cell < count; cell++) solution[row] -= matrix[row, cell] * solution[cell];
            solution[row] /= matrix[row, row];
        }
        return solution.All(double.IsFinite);
    }
}
