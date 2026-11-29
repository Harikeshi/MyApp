import { useState, type FormEvent } from "react";
import Modal from "../../components/Modal";
import { errorMessage } from "../../api/http";

interface Props {
  title: string;
  initialName?: string;
  onSave: (name: string) => Promise<void>;
  onClose: () => void;
}

/** Название раздела проекта: для нового и для переименования. */
export default function BranchDialog({ title, initialName = "", onSave, onClose }: Props) {
  const [name, setName] = useState(initialName);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const canSave = name.trim() !== "" && !busy;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (!canSave) return;
    setBusy(true);
    setError(null);
    try {
      await onSave(name.trim());
      onClose();
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  };

  return (
    <Modal
      title={title}
      onClose={onClose}
      footer={
        <>
          <button type="button" className="btn" onClick={onClose}>
            Отмена
          </button>
          <button type="submit" form="branch-form" className="btn btn-primary" disabled={!canSave}>
            {busy ? "Сохраняю…" : "Сохранить"}
          </button>
        </>
      }
    >
      <form id="branch-form" onSubmit={submit}>
        <label className="field">
          Название раздела
          <input type="text" value={name} maxLength={100} autoFocus onChange={(e) => setName(e.target.value)} />
        </label>
        {error && (
          <p className="modal-error" role="alert">
            {error}
          </p>
        )}
      </form>
    </Modal>
  );
}
