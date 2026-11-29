import { useEffect, useMemo, useState, type FormEvent } from "react";
import { errorMessage } from "../../api/http";
import type { Branch, Project, UserRef } from "../../api/projects";
import type { Todo } from "../../api/todos";
import { useAuth } from "../auth/AuthContext";
import ChatActionsMenu, { type MenuItem } from "../chats/ChatActionsMenu";
import ConfirmDialog from "../chats/ConfirmDialog";
import { startOfTodayMs } from "../todos/dates";
import TodoDialog from "../todos/TodoDialog";
import BranchDialog from "./BranchDialog";
import CalendarView from "./CalendarView";
import { addDays, addMonths, dayKey, dayTitle, monthGrid, startOfDay, startOfMonth } from "./calendarDates";
import TaskRow from "./TaskRow";
import TaskTree from "./TaskTree";
import { useCalendarTasks, useWorkspace } from "./useWorkspace";
import "./user.css";

type View = "tree" | "calendar";
type BranchDialogState = { project: Project; branch?: Branch } | null;

/** Время новой задачи, созданной из календаря: сегодня сейчас, другой день в 9:00. */
function dueFor(day: Date): string {
  const now = new Date();
  if (dayKey(day) === dayKey(now)) return now.toISOString();
  return new Date(day.getFullYear(), day.getMonth(), day.getDate(), 9, 0).toISOString();
}

/**
 * Вкладка «Пользователь»: дерево (проект, разделы, задачи) и календарь с задачами.
 * На широком экране рядом, на телефоне переключатель «Дерево / Календарь».
 */
export default function UserTab({ active }: { active: boolean }) {
  const { user } = useAuth();
  const me: UserRef = { id: user?.id ?? "", name: user?.name ?? "" };

  const ws = useWorkspace(active);
  const [view, setView] = useState<View>("tree");

  // календарь
  const [month, setMonth] = useState(() => startOfMonth(new Date()));
  const [selected, setSelected] = useState(() => startOfDay(new Date()));
  const [projectFilter, setProjectFilter] = useState(""); // "": все, "none": без проекта, иначе id
  const [hideDone, setHideDone] = useState(false);
  const [dayTitleInput, setDayTitleInput] = useState("");
  const [dayAddError, setDayAddError] = useState<string | null>(null);

  const days = useMemo(() => monthGrid(month), [month]);
  const cal = useCalendarTasks(active, days[0], addDays(days[41], 1), ws.version);

  // окна и меню
  const [menu, setMenu] = useState<{ anchor: DOMRect; items: MenuItem[] } | null>(null);
  const [editTodo, setEditTodo] = useState<Todo | null>(null);
  const [todoToDelete, setTodoToDelete] = useState<Todo | null>(null);
  const [branchDialog, setBranchDialog] = useState<BranchDialogState>(null);
  const [branchToDelete, setBranchToDelete] = useState<{ project: Project; branch: Branch } | null>(null);

  const projectOf = (id: number | null) => (id === null ? undefined : ws.projects.find((p) => p.id === id));
  const startOfToday = startOfTodayMs();

  // календарь: фильтры и раскладка по дням
  const visibleCalendarTasks = useMemo(
    () =>
      cal.tasks.filter((t) => {
        if (hideDone && t.isDone) return false;
        if (projectFilter === "") return true;
        if (projectFilter === "none") return t.projectId === null;
        return t.projectId === Number(projectFilter);
      }),
    [cal.tasks, hideDone, projectFilter],
  );
  const tasksByDay = useMemo(() => {
    const map = new Map<string, Todo[]>();
    for (const t of visibleCalendarTasks) {
      const key = dayKey(new Date(t.dueAt));
      const list = map.get(key);
      if (list) list.push(t);
      else map.set(key, [t]);
    }
    return map;
  }, [visibleCalendarTasks]);
  const selectedTasks = tasksByDay.get(dayKey(selected)) ?? [];

  // выбранный проект удалили: фильтр сбрасывается
  useEffect(() => {
    if (projectFilter !== "" && projectFilter !== "none" && ws.loaded && !ws.projects.some((p) => String(p.id) === projectFilter))
      setProjectFilter("");
  }, [projectFilter, ws.loaded, ws.projects]);

  const openTaskMenu = (todo: Todo, anchor: DOMRect) =>
    setMenu({
      anchor,
      items: [
        { label: "Изменить", icon: "✏️", onClick: () => setEditTodo(todo) },
        { label: "Удалить", icon: "🗑", danger: true, onClick: () => setTodoToDelete(todo) },
      ],
    });

  const openProjectMenu = (project: Project, anchor: DOMRect) =>
    setMenu({ anchor, items: [{ label: "Добавить раздел", icon: "➕", onClick: () => setBranchDialog({ project }) }] });

  const openBranchMenu = (project: Project, branch: Branch, anchor: DOMRect) =>
    setMenu({
      anchor,
      items: [
        { label: "Переименовать", icon: "✏️", onClick: () => setBranchDialog({ project, branch }) },
        { label: "Удалить раздел", icon: "🗑", danger: true, onClick: () => setBranchToDelete({ project, branch }) },
      ],
    });

  const addFromDay = async (e: FormEvent) => {
    e.preventDefault();
    const title = dayTitleInput.trim();
    if (!title) return;
    setDayAddError(null);
    try {
      await ws.addTask({
        title,
        priority: "normal",
        dueAt: dueFor(selected),
        assigneeId: null,
        branchId: null,
        projectId: projectFilter && projectFilter !== "none" ? Number(projectFilter) : null,
      });
      setDayTitleInput("");
    } catch (err) {
      setDayAddError(errorMessage(err));
    }
  };

  return (
    <div className="us" data-view={view}>
      <div className="us-switch" role="group" aria-label="Режим">
        <button type="button" className={view === "tree" ? "on" : ""} onClick={() => setView("tree")}>
          Дерево
        </button>
        <button type="button" className={view === "calendar" ? "on" : ""} onClick={() => setView("calendar")}>
          Календарь
        </button>
      </div>

      {ws.error && (
        <p className="us-error" role="alert">
          {ws.error}
        </p>
      )}

      <section className="us-col us-col-tree" aria-label="Проекты и задачи">
        <div className="us-toolbar">
          <h2>Проекты</h2>
          <label className="us-check">
            <input type="checkbox" checked={ws.includeDone} onChange={(e) => ws.setIncludeDone(e.target.checked)} />
            выполненные
          </label>
        </div>

        {!ws.loaded && !ws.error && <p className="us-muted">Загрузка…</p>}
        {ws.truncated && <p className="us-muted">Показана часть задач (много). Выполненные можно скрыть.</p>}

        {ws.loaded && (
          <TaskTree
            projects={ws.projects}
            tasks={ws.tasks}
            startOfToday={startOfToday}
            onToggle={(t, done) => void ws.toggle(t, done)}
            onTaskMenu={openTaskMenu}
            onProjectMenu={openProjectMenu}
            onBranchMenu={openBranchMenu}
            onQuickAdd={(projectId, branchId, title) =>
              ws.addTask({ title, priority: "normal", dueAt: null, assigneeId: null, projectId, branchId }).catch((e: unknown) => {
                window.alert(errorMessage(e));
              })
            }
          />
        )}
      </section>

      <section className="us-col us-col-cal" aria-label="Календарь">
        <div className="us-toolbar">
          <h2>Календарь</h2>
          <select value={projectFilter} aria-label="Проект" onChange={(e) => setProjectFilter(e.target.value)}>
            <option value="">Все проекты</option>
            <option value="none">Без проекта</option>
            {ws.projects.map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
          </select>
          <label className="us-check">
            <input type="checkbox" checked={hideDone} onChange={(e) => setHideDone(e.target.checked)} />
            скрыть выполненные
          </label>
        </div>

        {cal.error && (
          <p className="us-error" role="alert">
            {cal.error}
          </p>
        )}

        <CalendarView
          month={month}
          days={days}
          today={new Date()}
          selected={selected}
          tasksByDay={tasksByDay}
          onSelect={(d) => {
            setSelected(startOfDay(d));
            if (d.getMonth() !== month.getMonth()) setMonth(startOfMonth(d));
          }}
          onPrev={() => setMonth((m) => addMonths(m, -1))}
          onNext={() => setMonth((m) => addMonths(m, 1))}
          onToday={() => {
            setMonth(startOfMonth(new Date()));
            setSelected(startOfDay(new Date()));
          }}
          onOpenTask={(t) => (t.canManage ? setEditTodo(t) : undefined)}
        />

        <div className="us-day">
          <h3>{dayTitle(selected)}</h3>
          {selectedTasks.length === 0 && <p className="us-muted">В этот день задач нет</p>}
          <div className="us-day-list">
            {selectedTasks.map((t) => (
              <TaskRow
                key={t.id}
                todo={t}
                projectName={projectOf(t.projectId)?.name}
                overdue={!t.isDone && new Date(t.dueAt).getTime() < startOfToday}
                onToggle={(todo, done) => void ws.toggle(todo, done)}
                onMenu={openTaskMenu}
              />
            ))}
          </div>
          <form className="us-quick" onSubmit={addFromDay}>
            <input
              type="text"
              value={dayTitleInput}
              maxLength={200}
              placeholder="Новая задача на этот день, Enter"
              onChange={(e) => setDayTitleInput(e.target.value)}
            />
          </form>
          {dayAddError && (
            <p className="us-error" role="alert">
              {dayAddError}
            </p>
          )}
        </div>
      </section>

      {menu && <ChatActionsMenu anchor={menu.anchor} items={menu.items} onClose={() => setMenu(null)} />}

      {editTodo && (
        <TodoDialog
          todo={editTodo}
          me={me}
          project={projectOf(editTodo.projectId)}
          onClose={() => setEditTodo(null)}
          onSave={(input) => ws.edit(editTodo, input)}
        />
      )}

      {branchDialog && (
        <BranchDialog
          title={branchDialog.branch ? "Переименовать раздел" : "Новый раздел"}
          initialName={branchDialog.branch?.name}
          onClose={() => setBranchDialog(null)}
          onSave={(name) =>
            branchDialog.branch
              ? ws.renameBranch(branchDialog.project.id, branchDialog.branch.id, name)
              : ws.createBranch(branchDialog.project.id, name)
          }
        />
      )}

      {todoToDelete && (
        <ConfirmDialog
          title="Удалить задачу?"
          message={`«${todoToDelete.title}» будет удалена.`}
          confirmLabel="Удалить"
          onCancel={() => setTodoToDelete(null)}
          onConfirm={() => {
            const todo = todoToDelete;
            setTodoToDelete(null);
            void ws.remove(todo);
          }}
        />
      )}

      {branchToDelete && (
        <ConfirmDialog
          title="Удалить раздел?"
          message={`«${branchToDelete.branch.name}»: задачи раздела останутся в проекте «${branchToDelete.project.name}», без раздела.`}
          confirmLabel="Удалить"
          onCancel={() => setBranchToDelete(null)}
          onConfirm={() => {
            const target = branchToDelete;
            setBranchToDelete(null);
            void ws.deleteBranch(target.project.id, target.branch.id);
          }}
        />
      )}
    </div>
  );
}
