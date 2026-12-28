namespace Exhibit.Core;

public readonly record struct PointD(double X, double Y)
{
	public static PointD operator +(PointD a, PointD b)
	{
		return new PointD(a.X + b.X, a.Y + b.Y);
	}

	public static PointD operator -(PointD a, PointD b)
	{
		return new PointD(a.X - b.X, a.Y - b.Y);
	}
}
