import type { Todo } from "../../api/todos";
import { formatDue } from "../todos/dates";

interface Props {
  todo: Todo;
  /** Название проекта: показывается в календаре, где проект не очевиден. */
  projectName?: string;
  overdue?: boolean;
  onToggle: (todo: Todo, isDone: boolean) => void;
  onMenu: (todo: Todo, anchor: DOMRect) => void;
}

/** Строка задачи: галочка, название, срок, исполнитель, меню «⋯» (только тем, кто может менять задачу). */
export default function TaskRow({ todo, projectName, overdue, onToggle, onMenu }: Props) {
  const className = ["us-task", todo.isDone && "done", todo.priority === "high" && "high"].filter(Boolean).join(" ");

  return (
    <div className={className}>
      <input
        type="checkbox"
        checked={todo.isDone}
        aria-label={`Выполнено: ${todo.title}`}
        onChange={(e) => onToggle(todo, e.target.checked)}
      />
      <div className="us-task-body">
        <span className="us-task-title">{todo.title}</span>
        <span className="us-task-meta">
          <span className={overdue ? "us-due overdue" : "us-due"}>{formatDue(todo.dueAt)}</span>
          {todo.assigneeName && <span className="us-who">→ {todo.assigneeName}</span>}
          {projectName && <span className="us-proj">{projectName}</span>}
        </span>
      </div>
      {todo.canManage && (
        <button
          type="button"
          className="more-btn"
          aria-label={`Действия с задачей ${todo.title}`}
          aria-haspopup="menu"
          onClick={(e) => onMenu(todo, e.currentTarget.getBoundingClientRect())}
        >
          ⋯
        </button>
      )}
    </div>
  );
}
