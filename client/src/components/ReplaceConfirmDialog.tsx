import { useEffect, useRef } from "react";

// 1件の重複につき1回だけ表示する。親が key を変えて作り直すので、表示したら閉じずに親が消す
export function ReplaceConfirmDialog({
	fileName,
	onAnswered,
}: {
	fileName: string;
	onAnswered: (shouldReplace: boolean) => void;
}) {
	const dialogRef = useRef<HTMLDialogElement>(null);
	const noButtonRef = useRef<HTMLButtonElement>(null);
	// ボタンの2度押しや、Esc とボタンが重なったときに、同じ質問へ2回答えて置き換えを2回送らないため
	const hasAnsweredRef = useRef(false);

	useEffect(() => {
		dialogRef.current?.showModal();
		// うっかり Enter を押しても古いファイルが消えないよう、最初は「いいえ」を選んでおく。
		// autoFocus にしないのは、React が focus() を呼ぶのが showModal() の前で、閉じた <dialog> の中には移れないため
		noButtonRef.current?.focus();
	}, []);

	function answer(shouldReplace: boolean) {
		if (hasAnsweredRef.current) {
			return;
		}
		hasAnsweredRef.current = true;
		onAnswered(shouldReplace);
	}

	return (
		<dialog
			ref={dialogRef}
			className="replace-dialog"
			aria-labelledby="replace-dialog-message"
			// Esc で閉じたときは「いいえ」と同じにする。閉じるのは親が消すのに任せる
			onCancel={(event) => {
				event.preventDefault();
				answer(false);
			}}
		>
			<p id="replace-dialog-message" className="replace-dialog__message">
				「{fileName}」と同じ報告書がすでにあります。置き換えますか？
			</p>
			<p className="replace-dialog__note">
				指示・備考・金額・至急・請求済みはそのまま残ります
			</p>
			<div className="replace-dialog__buttons">
				<button
					type="button"
					className="replace-dialog__button replace-dialog__button--primary"
					onClick={() => answer(true)}
				>
					はい
				</button>
				<button
					ref={noButtonRef}
					type="button"
					className="replace-dialog__button"
					onClick={() => answer(false)}
				>
					いいえ
				</button>
			</div>
		</dialog>
	);
}
