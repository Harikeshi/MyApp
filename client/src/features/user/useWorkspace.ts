import { useCallback, useEffect, useRef, useState } from "react";
import { errorMessage } from "../../api/http";
import { addBranch, fetchProjects, removeBranch, renameBranch, type Project } from "../../api/projects";
import { createTodo, fetchCalendar, fetchTree, removeTodo, setTodoDone, updateTodo, type Todo, type TodoInput } from "../../api/todos";

const byName = (a: Project, b: Project) => a.name.localeCompare(b.name, "ru");

/**
 * Данные вкладки «Пользователь»: проекты (с разделами) и все видимые задачи для дерева.
 * После любого изменения всё перечитывается: это проще и надёжнее, чем вести копию на клиенте.
 */
export function useWorkspace(active: boolean) {
  const [projects, setProjects] = useState<Project[]>([]);
  const [tasks, setTasks] = useState<Todo[]>([]);
  const [truncated, setTruncated] = useState(false);
  const [includeDone, setIncludeDone] = useState(false);
  const [loaded, setLoaded] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [version, setVersion] = useState(0); // растёт после загрузки и изменений: по нему перезагружается календарь
  const seq = useRef(0);

  const load = useCallback(async () => {
    const mine = ++seq.current; // устаревший ответ не должен перезаписать новый
    try {
      const [list, tree] = await Promise.all([fetchProjects(), fetchTree(includeDone)]);
      if (mine !== seq.current) return;
      setProjects(list.sort(byName));
      setTasks(tree.items);
      setTruncated(tree.truncated);
      setError(null);
      setLoaded(true);
      setVersion((v) => v + 1);
    } catch (e) {
      if (mine === seq.current) setError(`Не удалось загрузить данные: ${errorMessage(e)}`);
    }
  }, [includeDone]);

  useEffect(() => {
    if (active) void load();
  }, [active, load]);

  /** Действие без окна: ошибка показывается строкой над деревом, потом данные перечитываются. */
  const run = useCallback(
    async (action: () => Promise<unknown>) => {
      try {
        await action();
      } catch (e) {
        setError(errorMessage(e));
      }
      await load();
    },
    [load],
  );

  const toggle = useCallback(
    (todo: Todo, isDone: boolean) => {
      setTasks((prev) => prev.map((t) => (t.id === todo.id ? { ...t, isDone } : t))); // галочка сразу
      return run(() => setTodoDone(todo.id, isDone));
    },
    [run],
  );

  const remove = useCallback((todo: Todo) => run(() => removeTodo(todo.id)), [run]);

  /** Ошибку сервера бросает: её показывает окно. */
  const edit = useCallback(
    async (todo: Todo, input: TodoInput) => {
      await updateTodo(todo.id, input);
      await load();
    },
    [load],
  );

  const addTask = useCallback(
    async (input: TodoInput & { projectId: number | null }) => {
      await createTodo(input);
      await load();
    },
    [load],
  );

  const replaceProject = (updated: Project) =>
    setProjects((prev) => prev.map((p) => (p.id === updated.id ? updated : p)));

  const createBranch = useCallback(async (projectId: number, name: string) => {
    replaceProject(await addBranch(projectId, name));
    setVersion((v) => v + 1);
  }, []);

  const renameBranchTo = useCallback(async (projectId: number, branchId: number, name: string) => {
    replaceProject(await renameBranch(projectId, branchId, name));
  }, []);

  /** Задачи удалённого раздела остаются в проекте без раздела, поэтому задачи перечитываются. */
  const deleteBranch = useCallback(
    (projectId: number, branchId: number) =>
      run(async () => {
        replaceProject(await removeBranch(projectId, branchId));
      }),
    [run],
  );

  return {
    projects, tasks, truncated, includeDone, setIncludeDone, loaded, error, version,
    toggle, remove, edit, addTask, createBranch, renameBranch: renameBranchTo, deleteBranch, reload: load,
  };
}

/** Задачи для календаря: диапазон видимых клеток. Перечитывается при смене диапазона и после изменений (version). */
export function useCalendarTasks(active: boolean, from: Date, to: Date, version: number) {
  const [tasks, setTasks] = useState<Todo[]>([]);
  const [error, setError] = useState<string | null>(null);

  const fromMs = from.getTime();
  const toMs = to.getTime();

  useEffect(() => {
    if (!active) return;
    const controller = new AbortController();
    fetchCalendar(new Date(fromMs), new Date(toMs), controller.signal)
      .then((list) => {
        setTasks(list);
        setError(null);
      })
      .catch((e: unknown) => {
        if (!controller.signal.aborted) setError(`Не удалось загрузить календарь: ${errorMessage(e)}`);
      });
    return () => controller.abort();
  }, [active, fromMs, toMs, version]);

  return { tasks, error };
}
