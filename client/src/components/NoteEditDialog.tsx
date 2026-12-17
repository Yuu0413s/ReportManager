import { useEffect, useRef, useState } from "react";

// サーバーの ReportService.MaxNoteLength と DB の CHECK 制約と同じ値
const maxNoteLength = 5000;

// 保存が成功するまで閉じない。失敗したときに閉じると、書いた長い備考が消えるため。
// 閉じるのは親が消すのに任せる（ReplaceConfirmDialog と同じ）
export function NoteEditDialog({
	reportLabel,
	initialNote,
	onSaveRequested,
	onClosed,
}: {
	reportLabel: string;
	initialNote: string | null;
	onSaveRequested: (note: string | null) => Promise<boolean>;
	onClosed: () => void;
}) {
	const dialogRef = useRef<HTMLDialogElement>(null);
	const textareaRef = useRef<HTMLTextAreaElement>(null);
	const [note, setNote] = useState(initialNote ?? "");
	const [isSaving, setIsSaving] = useState(false);
	const [isSaveFailed, setIsSaveFailed] = useState(false);

	// <textarea maxLength> を使わず自分で数えるのは、ブラウザが UTF-16 の単位で数えて絵文字を2文字とし、
	// サーバーと DB（どちらも1文字ずつ数える）とずれるため
	const noteLength = Array.from(note).length;
	const isTooLong = noteLength > maxNoteLength;

	useEffect(() => {
		dialogRef.current?.showModal();
		// autoFocus にしないのは、React が focus() を呼ぶのが showModal() の前で、閉じた <dialog> の中には移れないため
		textareaRef.current?.focus();
	}, []);

	async function saveNote() {
		// 2度押しで同じ備考を2回送らないため、保存中は受け付けない
		if (isSaving || isTooLong) {
			return;
		}
		setIsSaving(true);
		setIsSaveFailed(false);
		// 空や空白だけの備考は、サーバーが「備考なし」（null）として保存する
		const isSaved = await onSaveRequested(note);
		if (isSaved) {
			onClosed();
			return;
		}
		setIsSaving(false);
		setIsSaveFailed(true);
	}

	return (
		<dialog
			ref={dialogRef}
			className="note-dialog"
			aria-labelledby="note-dialog-heading"
			// Esc は保存せずに閉じる。保存中は閉じない（閉じたあとに保存が終わって、閉じる処理が2回走るのを防ぐため）
			onCancel={(event) => {
				event.preventDefault();
				if (!isSaving) {
					onClosed();
				}
			}}
			// ブラウザは、操作を挟まずに Esc を2回押すと preventDefault() を無視して閉じることがある（Chrome の CloseWatcher）。
			// 保存中に閉じられたら開き直す。閉じたままだと、保存が失敗したとき書いた備考とエラーが見えなくなるため
			onClose={() => {
				if (isSaving) {
					dialogRef.current?.showModal();
					return;
				}
				onClosed();
			}}
		>
			<h2 id="note-dialog-heading" className="note-dialog__heading">
				備考の編集（{reportLabel}）
			</h2>
			<textarea
				ref={textareaRef}
				className="note-dialog__textarea"
				aria-label="備考"
				rows={12}
				value={note}
				disabled={isSaving}
				onChange={(event) => setNote(event.target.value)}
			/>
			<p
				className={
					isTooLong
						? "note-dialog__counter note-dialog__counter--over"
						: "note-dialog__counter"
				}
			>
				{isTooLong && <span>{maxNoteLength}文字を超えています</span>}
				<span>
					{noteLength} / {maxNoteLength}
				</span>
			</p>
			{isSaveFailed && (
				<p className="note-dialog__error" role="alert">
					保存できませんでした。書いた内容は残っているので、もう一度保存してください
				</p>
			)}
			<div className="note-dialog__buttons">
				<button
					type="button"
					className="note-dialog__button note-dialog__button--primary"
					disabled={isSaving || isTooLong}
					onClick={() => void saveNote()}
				>
					保存
				</button>
				<button
					type="button"
					className="note-dialog__button"
					disabled={isSaving}
					onClick={onClosed}
				>
					キャンセル
				</button>
			</div>
		</dialog>
	);
}
