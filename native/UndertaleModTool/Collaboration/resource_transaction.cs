using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    internal sealed class ResourceTransaction
    {
        private readonly List<Action> restore = new();
        private bool completed;

        internal void Record(Action action)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));
            if (completed)
                throw new InvalidOperationException();
            restore.Add(action);
        }

        internal void RecordCount<T>(IList<T> values)
        {
            if (values == null)
                return;
            int original = values.Count;
            Record(() =>
            {
                if (values.Count < original)
                    throw new InvalidOperationException();
                while (values.Count > original)
                    values.RemoveAt(values.Count - 1);
            });
        }

        internal void RecordList<T>(IList<T> values) where T : class
        {
            if (values == null)
                return;
            var original = new List<T>(values);
            var originalSet = new HashSet<T>(original, ReferenceEqualityComparer.Instance);
            Record(() =>
            {
                for (int i = values.Count - 1; i >= 0; i--)
                    if (!originalSet.Contains(values[i]))
                        values.RemoveAt(i);
                for (int i = 0; i < original.Count; i++)
                {
                    if (i < values.Count && ReferenceEquals(values[i], original[i]))
                        continue;
                    int existing = i;
                    while (existing < values.Count && !ReferenceEquals(values[existing], original[i]))
                        existing++;
                    if (existing < values.Count)
                        values.RemoveAt(existing);
                    values.Insert(i, original[i]);
                }
                while (values.Count > original.Count)
                    values.RemoveAt(values.Count - 1);
            });
        }

        internal Task<T> RunAsync<T>(Func<T> apply, Func<Task> accept) =>
            RunAsync(async () =>
            {
                T result = apply();
                if (accept != null)
                    await accept();
                return result;
            });

        internal async Task<T> RunAsync<T>(Func<Task<T>> apply)
        {
            try
            {
                T result = await apply();
                Complete();
                return result;
            }
            catch (Exception error)
            {
                Exception failure = Rollback(error);
                if (ReferenceEquals(failure, error))
                    throw;
                throw failure;
            }
        }

        internal void Complete()
        {
            completed = true;
            restore.Clear();
        }

        internal Exception Rollback(Exception original)
        {
            if (completed)
                return original;
            var failures = new List<Exception>();
            for (int i = restore.Count - 1; i >= 0; i--)
            {
                try
                {
                    restore[i]();
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
            }
            restore.Clear();
            completed = true;
            if (failures.Count == 0)
                return original;
            failures.Insert(0, original);
            return new AggregateException(failures);
        }
    }
}
