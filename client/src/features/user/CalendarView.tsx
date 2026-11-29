import type { Todo } from "../../api/todos";
import { WEEKDAYS, dayKey, monthTitle, timeOf } from "./calendarDates";

interface Props {
  month: Date;
  days: Date[];
  today: Date;
  selected: Date;
  tasksByDay: Map<string, Todo[]>;
  onSelect: (day: Date) => void;
  onPrev: () => void;
  onNext: () => void;
  onToday: () => void;
  onOpenTask: (todo: Todo) => void;
}

const MAX_CHIPS = 3;

/** Календарь на месяц (неделя с понедельника). В клетке до трёх задач, остальные «ещё N»; клик по дню открывает его список. */
export default function CalendarView({ month, days, today, selected, tasksByDay, onSelect, onPrev, onNext, onToday, onOpenTask }: Props) {
  const todayKey = dayKey(today);
  const selectedKey = dayKey(selected);

  return (
    <div className="cal">
      <div className="cal-head">
        <button type="button" className="btn" aria-label="Предыдущий месяц" onClick={onPrev}>
          ‹
        </button>
        <h3>{monthTitle(month)}</h3>
        <button type="button" className="btn" aria-label="Следующий месяц" onClick={onNext}>
          ›
        </button>
        <button type="button" className="btn cal-today" onClick={onToday}>
          Сегодня
        </button>
      </div>

      <div className="cal-grid" role="grid" aria-label={monthTitle(month)}>
        {WEEKDAYS.map((d) => (
          <div key={d} className="cal-wd" role="columnheader">
            {d}
          </div>
        ))}

        {days.map((day) => {
          const key = dayKey(day);
          const list = tasksByDay.get(key) ?? [];
          const cls = [
            "cal-day",
            day.getMonth() !== month.getMonth() && "other",
            key === todayKey && "today",
            key === selectedKey && "selected",
          ]
            .filter(Boolean)
            .join(" ");

          return (
            <div key={key} className={cls} role="gridcell" tabIndex={0} onClick={() => onSelect(day)} onKeyDown={(e) => (e.key === "Enter" || e.key === " ") && onSelect(day)}>
              <span className="cal-num">{day.getDate()}</span>
              {list.slice(0, MAX_CHIPS).map((t) => (
                <button
                  key={t.id}
                  type="button"
                  className={`cal-chip ${t.priority}${t.isDone ? " done" : ""}`}
                  title={`${timeOf(t.dueAt)} ${t.title}`}
                  onClick={(e) => {
                    e.stopPropagation(); // клик по задаче не должен просто выбирать день
                    onSelect(day);
                    onOpenTask(t);
                  }}
                >
                  <span className="cal-chip-time">{timeOf(t.dueAt)}</span> {t.title}
                </button>
              ))}
              {list.length > MAX_CHIPS && <span className="cal-more">ещё {list.length - MAX_CHIPS}</span>}
            </div>
          );
        })}
      </div>
    </div>
  );
}
