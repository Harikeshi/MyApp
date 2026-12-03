import { Component, type ErrorInfo, type ReactNode } from "react";

interface State {
  error: Error | null;
}

/**
 * Ловит ошибку отрисовки: без неё React при любом исключении в компоненте убирает всё дерево,
 * и на телефоне остаётся пустая белая страница без единой подсказки.
 */
export default class ErrorBoundary extends Component<{ children: ReactNode }, State> {
  state: State = { error: null };

  static getDerivedStateFromError(error: Error): State {
    return { error };
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error(error, info.componentStack);
  }

  render() {
    const { error } = this.state;
    if (!error) return this.props.children;

    return (
      <div className="boot-error" role="alert">
        <h1>Что-то пошло не так</h1>
        <pre>{error.message}</pre>
        <button type="button" onClick={() => location.reload()}>
          Обновить страницу
        </button>
      </div>
    );
  }
}
