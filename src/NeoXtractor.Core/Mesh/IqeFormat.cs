using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>Inter-Quake Export converter (port of mesh_converter/formats/iqe.py).</summary>
public static class IqeFormat
{
    public const string Name = "Inter-Quake Export (IQE) Format";

    public const string Extension = ".iqe";

    public static byte[] Convert(MeshData mesh)
    {
        var builder = new StringBuilder();

        var boneTranslate = new List<double[]>();
        var boneRotation = new List<double[]>();
        if (mesh.HasBones)
        {
            var boneCount = mesh.Bones.Parents.Count;
            for (var i = 0; i < boneCount; i++)
            {
                var matrix = Matrix4.Identity;
                var parentNode = mesh.Bones.Parents[i];
                if (parentNode >= 0)
                {
                    matrix = mesh.Bones.Matrix[parentNode];
                }

                var relative = Matrix4.Multiply(mesh.Bones.Matrix[i], matrix.Inverse());
                var transposed = relative.Transpose();
                boneTranslate.Add([transposed[0, 3], transposed[1, 3], transposed[2, 3]]);
                boneRotation.Add(QuaternionFromMatrix(transposed));
            }
        }

        builder.Append("# Inter-Quake Export\n");
        builder.Append('\n');

        Dictionary<int, int> oldToNew;
        if (mesh.HasBones)
        {
            var parentChild = new Dictionary<int, List<int>>();
            oldToNew = [];
            var indexPool = new[] { -1 };

            for (var i = 0; i < mesh.Bones.Parents.Count; i++)
            {
                var parent = mesh.Bones.Parents[i];
                if (!parentChild.TryGetValue(parent, out var children))
                {
                    children = [];
                    parentChild[parent] = children;
                }

                children.Add(i);
            }

            void PrintJoint(int index, int parentIndex)
            {
                builder.Append("joint \"").Append(mesh.Bones.Names[index]).Append("\" ")
                    .Append(parentIndex).Append('\n');
                var translate = boneTranslate[index];
                var rotation = boneRotation[index];
                builder.Append("pq ")
                    .Append(PyFloat.Repr(-translate[0])).Append(' ')
                    .Append(PyFloat.Repr(translate[1])).Append(' ')
                    .Append(PyFloat.Repr(translate[2])).Append(' ')
                    .Append(PyFloat.Repr(rotation[1])).Append(' ')
                    .Append(PyFloat.Repr(-rotation[2])).Append(' ')
                    .Append(PyFloat.Repr(-rotation[3])).Append(' ')
                    .Append(PyFloat.Repr(rotation[0])).Append('\n');
            }

            void DeepFirstSearch(int index, int[] pool, int parentIndex, int depth)
            {
                if (depth > 1000)
                {
                    throw new InvalidOperationException("maximum recursion depth exceeded");
                }

                pool[0]++;
                var currentNodeIndex = pool[0];
                oldToNew[index] = currentNodeIndex;
                PrintJoint(index, parentIndex);
                if (parentChild.TryGetValue(index, out var children))
                {
                    foreach (var child in children)
                    {
                        DeepFirstSearch(child, pool, currentNodeIndex, depth + 1);
                    }
                }
            }

            var rootIndex = mesh.Bones.Parents.IndexOf(-1);
            if (rootIndex < 0)
            {
                for (var i = 0; i < mesh.Bones.Names.Count; i++)
                {
                    oldToNew[i] = i;
                    var parent = i < mesh.Bones.Parents.Count ? mesh.Bones.Parents[i] : -1;
                    PrintJoint(i, parent != -1 ? parent : -1);
                }
            }
            else
            {
                DeepFirstSearch(rootIndex, indexPool, -1, 0);
            }

            builder.Append('\n');
        }
        else
        {
            oldToNew = [];
        }

        builder.Append("mesh mesh0\n");
        builder.Append("material \"mesh0Mat\"\n");
        builder.Append('\n');

        foreach (var position in mesh.Mesh.Position)
        {
            builder.Append("vp ")
                .Append(PyFloat.Repr(-position[0])).Append(' ')
                .Append(PyFloat.Repr(position[1])).Append(' ')
                .Append(PyFloat.Repr(position[2])).Append('\n');
        }

        builder.Append('\n');

        foreach (var normal in mesh.Mesh.Normal)
        {
            builder.Append("vn ")
                .Append(PyFloat.Repr(-normal[0])).Append(' ')
                .Append(PyFloat.Repr(normal[1])).Append(' ')
                .Append(PyFloat.Repr(normal[2])).Append('\n');
        }

        builder.Append('\n');

        if (mesh.HasUvs)
        {
            foreach (var uv in mesh.Mesh.Uv)
            {
                builder.Append("vt ")
                    .Append(PyFloat.Repr(uv[0])).Append(' ')
                    .Append(PyFloat.Repr(1 - uv[1])).Append('\n');
            }

            builder.Append('\n');
        }

        if (mesh.HasBones)
        {
            for (var i = 0; i < mesh.Bones.Joints.Count; i++)
            {
                var boneIndices = mesh.Bones.Joints[i];
                builder.Append("vb");
                var count = Math.Min(4, boneIndices.Length);
                for (var j = 0; j < count; j++)
                {
                    var value = boneIndices[j];
                    if (value is 255 or 65535)
                    {
                        break;
                    }

                    var mapped = oldToNew.TryGetValue(value, out var newIndex) ? newIndex : value;
                    var weight = i < mesh.Bones.Weights.Count && j < mesh.Bones.Weights[i].Length
                        ? mesh.Bones.Weights[i][j]
                        : 0.0;
                    builder.Append(' ').Append(mapped).Append(' ').Append(PyFloat.Repr(weight));
                }

                builder.Append('\n');
            }

            builder.Append('\n');
        }

        foreach (var face in mesh.Mesh.Face)
        {
            builder.Append("fm ").Append(face[2]).Append(' ').Append(face[0]).Append(' ').Append(face[1]).Append('\n');
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    /// <summary>
    /// Port of quaternion_from_matrix(): Jacobi eigen decomposition of the
    /// symmetric 4x4 matrix, then the eigenvector of the largest eigenvalue.
    /// </summary>
    private static double[] QuaternionFromMatrix(Matrix4 matrix)
    {
        var m00 = matrix[0, 0];
        var m01 = matrix[0, 1];
        var m02 = matrix[0, 2];
        var m10 = matrix[1, 0];
        var m11 = matrix[1, 1];
        var m12 = matrix[1, 2];
        var m20 = matrix[2, 0];
        var m21 = matrix[2, 1];
        var m22 = matrix[2, 2];

        var smatrix = new[,]
        {
            { m00 - m11 - m22, 0.0, 0.0, 0.0 },
            { m01 + m10, m11 - m00 - m22, 0.0, 0.0 },
            { m02 + m20, m12 + m21, m22 - m00 - m11, 0.0 },
            { m21 - m12, m02 - m20, m10 - m01, m00 + m11 + m22 },
        };

        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                smatrix[row, column] /= 3.0;
            }
        }

        SymmetricEigen4(smatrix, out var values, out var vectors);
        var index = 0;
        for (var i = 1; i < 4; i++)
        {
            if (values[i] > values[index])
            {
                index = i;
            }
        }

        var q = new[] { vectors[3, index], vectors[0, index], vectors[1, index], vectors[2, index] };
        if (q[0] < 0.0)
        {
            for (var i = 0; i < 4; i++)
            {
                q[i] = -q[i];
            }
        }

        return q;
    }

    private static void SymmetricEigen4(double[,] input, out double[] values, out double[,] vectors)
    {
        var a = (double[,])input.Clone();
        var v = new double[4, 4];
        for (var i = 0; i < 4; i++)
        {
            v[i, i] = 1.0;
        }

        for (var sweep = 0; sweep < 60; sweep++)
        {
            var offDiagonal = 0.0;
            for (var p = 0; p < 3; p++)
            {
                for (var q = p + 1; q < 4; q++)
                {
                    offDiagonal += a[p, q] * a[p, q];
                }
            }

            if (offDiagonal < 1e-30)
            {
                break;
            }

            for (var p = 0; p < 4; p++)
            {
                for (var q = p + 1; q < 4; q++)
                {
                    var apq = a[p, q];
                    if (Math.Abs(apq) < 1e-300)
                    {
                        continue;
                    }

                    var theta = (a[q, q] - a[p, p]) / (2.0 * apq);
                    var t = theta == 0.0
                        ? 1.0
                        : Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1.0));
                    var c = 1.0 / Math.Sqrt(t * t + 1.0);
                    var s = t * c;

                    for (var k = 0; k < 4; k++)
                    {
                        var akp = a[k, p];
                        var akq = a[k, q];
                        a[k, p] = c * akp - s * akq;
                        a[k, q] = s * akp + c * akq;
                    }

                    for (var k = 0; k < 4; k++)
                    {
                        var apk = a[p, k];
                        var aqk = a[q, k];
                        a[p, k] = c * apk - s * aqk;
                        a[q, k] = s * apk + c * aqk;
                    }

                    for (var k = 0; k < 4; k++)
                    {
                        var vkp = v[k, p];
                        var vkq = v[k, q];
                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;
                    }
                }
            }
        }

        values = [a[0, 0], a[1, 1], a[2, 2], a[3, 3]];
        vectors = v;
    }
}
