import { useEffect, useRef } from "react";

// 「削除」を押した1回につき1回だけ表示する。表示したら閉じずに親が消す（ReplaceConfirmDialog と同じ形）。
// window.confirm にしないのは、ブラウザの見た目になり、ほかのポップアップとそろわないため
export function DeleteConfirmDialog({
	reportLabel,
	onAnswered,
}: {
	reportLabel: string;
	onAnswered: (shouldDelete: boolean) => void;
}) {
	const dialogRef = useRef<HTMLDialogElement>(null);
	const noButtonRef = useRef<HTMLButtonElement>(null);
	// ボタンの2度押しや、Esc とボタンが重なったときに、同じ質問へ2回答えて削除を2回送らないため
	const hasAnsweredRef = useRef(false);

	useEffect(() => {
		dialogRef.current?.showModal();
		// 削除は元に戻せないので、うっかり Enter を押しても消えないよう、最初は「いいえ」を選んでおく。
		// autoFocus にしないのは、React が focus() を呼ぶのが showModal() の前で、閉じた <dialog> の中には移れないため
		noButtonRef.current?.focus();
	}, []);

	function answer(shouldDelete: boolean) {
		if (hasAnsweredRef.current) {
			return;
		}
		hasAnsweredRef.current = true;
		onAnswered(shouldDelete);
	}

	return (
		<dialog
			ref={dialogRef}
			className="delete-dialog"
			aria-labelledby="delete-dialog-message"
			// Esc で閉じたときは「いいえ」と同じにする。閉じるのは親が消すのに任せる
			onCancel={(event) => {
				event.preventDefault();
				answer(false);
			}}
		>
			<p id="delete-dialog-message" className="delete-dialog__message">
				「{reportLabel}」を削除しますか？
			</p>
			<p className="delete-dialog__note">Word ファイルも消え、元に戻せません</p>
			<div className="delete-dialog__buttons">
				<button
					type="button"
					className="delete-dialog__button delete-dialog__button--primary"
					onClick={() => answer(true)}
				>
					はい
				</button>
				<button
					ref={noButtonRef}
					type="button"
					className="delete-dialog__button"
					onClick={() => answer(false)}
				>
					いいえ
				</button>
			</div>
		</dialog>
	);
}
