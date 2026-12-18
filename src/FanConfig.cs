using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace GpuFanController
{
    internal sealed class FanCurvePoint
    {
        public double Temperature;
        public int DutyPercent;
    }

    internal sealed class FanCurve
    {
        public readonly List<FanCurvePoint> Points = new List<FanCurvePoint>();

        public void Add(double temperature, int dutyPercent)
        {
            FanCurvePoint p = new FanCurvePoint();
            p.Temperature = temperature;
            p.DutyPercent = dutyPercent;
            Points.Add(p);
        }

        public int GetDuty(double temperature, int minPercent)
        {
            if (Points.Count == 0)
                return 100;

            int duty;
            if (temperature <= Points[0].Temperature)
            {
                duty = Points[0].DutyPercent;
            }
            else if (temperature >= Points[Points.Count - 1].Temperature)
            {
                duty = Points[Points.Count - 1].DutyPercent;
            }
            else
            {
                duty = Points[Points.Count - 1].DutyPercent;
                for (int i = 0; i < Points.Count - 1; i++)
                {
                    FanCurvePoint a = Points[i];
                    FanCurvePoint b = Points[i + 1];
                    if (temperature >= a.Temperature && temperature <= b.Temperature)
                    {
                        double span = b.Temperature - a.Temperature;
                        double ratio = span <= 0 ? 0 : (temperature - a.Temperature) / span;
                        duty = (int)Math.Round(a.DutyPercent + ratio * (b.DutyPercent - a.DutyPercent),
                            MidpointRounding.AwayFromZero);
                        break;
                    }
                }
            }

            if (duty < minPercent)
                duty = minPercent;
            if (duty > 100)
                duty = 100;
            return duty;
        }

        public int GetDuty(double temperature, int minPercent, double force100Temp)
        {
            if (Points.Count == 0)
                return 100;

            int duty;
            if (temperature >= force100Temp - 0.0001)
            {
                duty = 100;
            }
            else
            {
                // The right endpoint is an implicit (force100Temp, 100) point.
                // Ignore stored points at or beyond it so the last segment
                // interpolates smoothly into 100% instead of jumping there.
                int belowCount = 0;
                while (belowCount < Points.Count &&
                       Points[belowCount].Temperature < force100Temp - 0.0001)
                {
                    belowCount++;
                }

                if (belowCount == 0)
                {
                    duty = 100;
                }
                else if (temperature <= Points[0].Temperature)
                {
                    duty = Points[0].DutyPercent;
                }
                else
                {
                    duty = 100;
                    for (int i = 0; i < belowCount; i++)
                    {
                        double nextTemp;
                        int nextDuty;
                        if (i + 1 < belowCount)
                        {
                            nextTemp = Points[i + 1].Temperature;
                            nextDuty = Points[i + 1].DutyPercent;
                        }
                        else
                        {
                            nextTemp = force100Temp;
                            nextDuty = 100;
                        }

                        if (temperature <= nextTemp)
                        {
                            double span = nextTemp - Points[i].Temperature;
                            double ratio = span <= 0 ? 0 : (temperature - Points[i].Temperature) / span;
                            duty = (int)Math.Round(Points[i].DutyPercent +
                                                   ratio * (nextDuty - Points[i].DutyPercent),
                                MidpointRounding.AwayFromZero);
                            break;
                        }
                    }
                }
            }

            if (duty < minPercent)
                duty = minPercent;
            if (duty > 100)
                duty = 100;
            return duty;
        }
    }

    internal sealed class FanControlConfig
    {
        public readonly FanCurve Cpu = new FanCurve();
        public readonly FanCurve Gpu = new FanCurve();
        public int MinPercent = 20;
        public int UpStepPercent = 10;
        public int DownStepPercent = 5;
        public double CpuForce100Temp = 92;
        public double GpuForce100Temp = 84;

        public static FanControlConfig CreateDefault()
        {
            FanControlConfig c = new FanControlConfig();

            c.Cpu.Add(35, 20);
            c.Cpu.Add(45, 20);
            c.Cpu.Add(55, 25);
            c.Cpu.Add(60, 30);
            c.Cpu.Add(65, 35);
            c.Cpu.Add(70, 45);
            c.Cpu.Add(75, 60);
            c.Cpu.Add(80, 80);
            c.Cpu.Add(85, 100);

            c.Gpu.Add(35, 30);
            c.Gpu.Add(45, 30);
            c.Gpu.Add(50, 30);
            c.Gpu.Add(55, 35);
            c.Gpu.Add(60, 40);
            c.Gpu.Add(65, 50);
            c.Gpu.Add(70, 65);
            c.Gpu.Add(75, 80);
            c.Gpu.Add(80, 100);

            c.MinPercent = 20;
            c.UpStepPercent = 10;
            c.DownStepPercent = 5;
            c.CpuForce100Temp = 92;
            c.GpuForce100Temp = 84;
            return c;
        }

        public static FanControlConfig Load(string path, out string error)
        {
            error = null;
            if (!File.Exists(path))
                return CreateDefault();

            FanControlConfig c = new FanControlConfig();
            c.Cpu.Points.Clear();
            c.Gpu.Points.Clear();

            bool sawCpu = false;
            bool sawGpu = false;
            string section = null;
            string[] lines;
            try
            {
                lines = File.ReadAllLines(path);
            }
            catch (Exception ex)
            {
                error = "Cannot read " + path + ": " + ex.Message;
                return null;
            }

            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string line = lines[lineIndex].Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";"))
                    continue;

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    section = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant();
                    if (section == "cpu") sawCpu = true;
                    else if (section == "gpu") sawGpu = true;
                    else if (section != "safety")
                    {
                        error = "Line " + (lineIndex + 1) + ": unknown section [" + section + "]";
                        return null;
                    }
                    continue;
                }

                int equals = line.IndexOf('=');
                if (equals <= 0)
                {
                    error = "Line " + (lineIndex + 1) + ": expected key=value";
                    return null;
                }

                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();

                if (section == "cpu" || section == "gpu")
                {
                    double temperature;
                    int duty;
                    if (!double.TryParse(key, NumberStyles.Float, CultureInfo.InvariantCulture, out temperature) ||
                        !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out duty))
                    {
                        error = "Line " + (lineIndex + 1) + ": curve entries must be temperature=duty";
                        return null;
                    }
                    if (section == "cpu")
                        c.Cpu.Add(temperature, duty);
                    else
                        c.Gpu.Add(temperature, duty);
                }
                else if (section == "safety")
                {
                    int intValue;
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out intValue))
                    {
                        error = "Line " + (lineIndex + 1) + ": safety value must be an integer";
                        return null;
                    }
                    string k = key.ToLowerInvariant();
                    if (k == "min_percent")
                        c.MinPercent = intValue;
                    else if (k == "up_step_percent")
                        c.UpStepPercent = intValue;
                    else if (k == "down_step_percent")
                        c.DownStepPercent = intValue;
                    else if (k == "cpu_force_100")
                        c.CpuForce100Temp = intValue;
                    else if (k == "gpu_force_100")
                        c.GpuForce100Temp = intValue;
                    else
                    {
                        error = "Line " + (lineIndex + 1) + ": unknown safety key '" + key + "'";
                        return null;
                    }
                }
                else
                {
                    error = "Line " + (lineIndex + 1) + ": entry outside a section";
                    return null;
                }
            }

            if (!sawCpu || !sawGpu)
            {
                error = "The file must contain both [Cpu] and [Gpu] sections.";
                return null;
            }

            error = Validate(c);
            if (error != null)
                return null;
            return c;
        }

        private static string Validate(FanControlConfig c)
        {
            if (c.MinPercent < 0 || c.MinPercent > 100)
                return "min_percent must be between 0 and 100.";
            if (c.UpStepPercent < 1 || c.UpStepPercent > 100)
                return "up_step_percent must be between 1 and 100.";
            if (c.DownStepPercent < 1 || c.DownStepPercent > 100)
                return "down_step_percent must be between 1 and 100.";
            if (c.CpuForce100Temp < 60 || c.CpuForce100Temp > 110)
                return "cpu_force_100 must be between 60 and 110.";
            if (c.GpuForce100Temp < 60 || c.GpuForce100Temp > 110)
                return "gpu_force_100 must be between 60 and 110.";

            string e = ValidateCurve("Cpu", c.Cpu, c.MinPercent);
            if (e != null)
                return e;
            e = ValidateCurve("Gpu", c.Gpu, c.MinPercent);
            if (e != null)
                return e;
            return null;
        }

        private static string ValidateCurve(string name, FanCurve curve, int minPercent)
        {
            if (curve.Points.Count < 2)
                return name + " needs at least two temperature/duty points.";
            if (curve.Points.Count > 32)
                return name + " has more than 32 points.";

            for (int i = 0; i < curve.Points.Count; i++)
            {
                FanCurvePoint p = curve.Points[i];
                if (p.Temperature < 0 || p.Temperature > 110)
                    return name + " point " + (i + 1) + ": temperature must be between 0 and 110.";
                if (p.DutyPercent < 0 || p.DutyPercent > 100)
                    return name + " point " + (i + 1) + ": duty must be between 0 and 100.";
                if (p.DutyPercent < minPercent)
                    return name + " point " + (i + 1) + ": duty " + p.DutyPercent +
                           " is below min_percent " + minPercent + ".";
                if (i > 0 && p.Temperature <= curve.Points[i - 1].Temperature)
                    return name + " point " + (i + 1) + ": temperatures must be strictly increasing.";
                if (i > 0 && p.DutyPercent < curve.Points[i - 1].DutyPercent)
                    return name + " point " + (i + 1) + ": duty must not decrease as temperature increases.";
            }
            return null;
        }
    }
}
