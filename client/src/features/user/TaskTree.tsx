import { useState, type FormEvent } from "react";
import type { Branch, Project } from "../../api/projects";
import type { Todo } from "../../api/todos";
import TaskRow from "./TaskRow";

interface Props {
  projects: Project[];
  tasks: Todo[];
  startOfToday: number;
  onToggle: (todo: Todo, isDone: boolean) => void;
  onTaskMenu: (todo: Todo, anchor: DOMRect) => void;
  onProjectMenu: (project: Project, anchor: DOMRect) => void;
  onBranchMenu: (project: Project, branch: Branch, anchor: DOMRect) => void;
  onQuickAdd: (projectId: number | null, branchId: number | null, title: string) => Promise<void>;
}

/** Добавление задачи прямо в раздел: ссылка «+ задача» раскрывается в строку ввода. */
function QuickAdd({ onAdd }: { onAdd: (title: string) => Promise<void> }) {
  const [open, setOpen] = useState(false);
  const [title, setTitle] = useState("");
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const text = title.trim();
    if (!text || busy) return;
    setBusy(true);
    try {
      await onAdd(text);
      setTitle("");
    } finally {
      setBusy(false);
    }
  };

  if (!open)
    return (
      <button type="button" className="us-add" onClick={() => setOpen(true)}>
        + задача
      </button>
    );

  return (
    <form className="us-quick" onSubmit={submit}>
      <input
        type="text"
        value={title}
        maxLength={200}
        autoFocus
        placeholder="Название задачи, Enter"
        onChange={(e) => setTitle(e.target.value)}
        onKeyDown={(e) => e.key === "Escape" && setOpen(false)}
        onBlur={() => !title && setOpen(false)}
      />
    </form>
  );
}

/** Дерево: проект, его разделы (branches), задачи; отдельно задачи без проекта и задачи проекта без раздела. */
export default function TaskTree({ projects, tasks, startOfToday, onToggle, onTaskMenu, onProjectMenu, onBranchMenu, onQuickAdd }: Props) {
  const [collapsed, setCollapsed] = useState<Set<string>>(new Set());

  const toggleNode = (key: string) =>
    setCollapsed((prev) => {
      const next = new Set(prev);
      if (!next.delete(key)) next.add(key);
      return next;
    });

  const Caret = ({ id, count }: { id: string; count: number }) => (
    <button
      type="button"
      className="us-caret"
      aria-expanded={!collapsed.has(id)}
      aria-label={collapsed.has(id) ? "Развернуть" : "Свернуть"}
      onClick={() => toggleNode(id)}
    >
      {collapsed.has(id) ? "▸" : "▾"}
      <span className="us-count">{count}</span>
    </button>
  );

  const taskList = (list: Todo[], projectId: number | null, branchId: number | null) => (
    <ul className="us-tasks">
      {list.map((t) => (
        <li key={t.id}>
          <TaskRow
            todo={t}
            overdue={!t.isDone && new Date(t.dueAt).getTime() < startOfToday}
            onToggle={onToggle}
            onMenu={onTaskMenu}
          />
        </li>
      ))}
      <li>
        <QuickAdd onAdd={(title) => onQuickAdd(projectId, branchId, title)} />
      </li>
    </ul>
  );

  const noProject = tasks.filter((t) => t.projectId === null);

  return (
    <ul className="us-tree" role="tree">
      {projects.map((p) => {
        const own = tasks.filter((t) => t.projectId === p.id);
        const key = `p${p.id}`;
        const unsorted = own.filter((t) => t.branchId === null || !p.branches.some((b) => b.id === t.branchId));

        return (
          <li key={p.id} role="treeitem" aria-expanded={!collapsed.has(key)}>
            <div className="us-node us-project">
              <Caret id={key} count={own.length} />
              <span className="us-name">{p.name}</span>
              {!p.isOwner && <span className="us-owner">владелец: {p.ownerName}</span>}
              {p.isOwner && (
                <button
                  type="button"
                  className="more-btn"
                  aria-label={`Действия с проектом ${p.name}`}
                  aria-haspopup="menu"
                  onClick={(e) => onProjectMenu(p, e.currentTarget.getBoundingClientRect())}
                >
                  ⋯
                </button>
              )}
            </div>

            {!collapsed.has(key) && (
              <ul className="us-children" role="group">
                {p.branches.map((b) => {
                  const inBranch = own.filter((t) => t.branchId === b.id);
                  const bKey = `b${b.id}`;
                  return (
                    <li key={b.id} role="treeitem" aria-expanded={!collapsed.has(bKey)}>
                      <div className="us-node us-branch">
                        <Caret id={bKey} count={inBranch.length} />
                        <span className="us-name">{b.name}</span>
                        {p.isOwner && (
                          <button
                            type="button"
                            className="more-btn"
                            aria-label={`Действия с разделом ${b.name}`}
                            aria-haspopup="menu"
                            onClick={(e) => onBranchMenu(p, b, e.currentTarget.getBoundingClientRect())}
                          >
                            ⋯
                          </button>
                        )}
                      </div>
                      {!collapsed.has(bKey) && taskList(inBranch, p.id, b.id)}
                    </li>
                  );
                })}

                {/* задачи проекта без раздела */}
                {(unsorted.length > 0 || p.branches.length === 0) && (
                  <li>
                    {p.branches.length > 0 && <div className="us-node us-loose">Без раздела</div>}
                    {taskList(unsorted, p.id, null)}
                  </li>
                )}
              </ul>
            )}
          </li>
        );
      })}

      <li role="treeitem" aria-expanded={!collapsed.has("none")}>
        <div className="us-node us-project">
          <Caret id="none" count={noProject.length} />
          <span className="us-name">Без проекта</span>
        </div>
        {!collapsed.has("none") && <div className="us-children">{taskList(noProject, null, null)}</div>}
      </li>
    </ul>
  );
}
