import { type DragEvent, useState } from "react";
import {
	ApiResponseError,
	type FileNameError,
	type ReportUploadResponse,
	replaceReportFile,
	uploadReports,
} from "../api/reports.ts";
import { ReplaceConfirmDialog } from "./ReplaceConfirmDialog.tsx";

// Record にしているのは、サーバーに理由が増えたとき、ここに文を足し忘れると型チェックで落ちるようにするため
const fileNameErrorMessages: Record<FileNameError, string> = {
	InvalidExtension: ".docx のファイルではありません",
	InvalidPrefix: "名前が「作業報告書_」で始まっていません",
	InvalidDateFormat: "作業日が8桁の数字（yyyymmdd）になっていません",
	NonexistentDate: "作業日が存在しない日付です",
	InvalidSequenceNumber:
		"連番の形が正しくありません（-1、-2 … の形にしてください）",
	EmptyFacilityName: "施設名がありません",
	InvalidFacilityNameCharacter: "施設名に使えない文字が入っています",
};

const payloadTooLargeStatus = 413;

// サーバーがフォームを読むときの件数の上限（ReportEndpoints.cs の MaxFilesPerUpload）と同じ値。
// 超えるとサーバーは理由の分からない 400 で断るので、送る前に数えて知らせる
const maxFilesPerUpload = 1024;

const checkReportsHint = "登録できたものがあるか、一覧で確かめてください";

type UploadOutcome =
	| { kind: "registered" }
	// error が null なのはサーバーの不具合のときだけ（Invalid には必ず理由が入る）
	| { kind: "invalid"; error: FileNameError | null }
	| { kind: "awaitingReplace"; reportId: number }
	| { kind: "replacing" }
	| { kind: "replaced" }
	| { kind: "notReplaced" }
	// status は失敗の応答の状態コード。通信そのものの失敗など、状態コードが無いときは null
	| { kind: "replaceFailed"; status: number | null };

type UploadResultRow = {
	// 置き換えるときに送り直すので、送ったファイルそのものを持っておく
	file: File;
	fileName: string;
	outcome: UploadOutcome;
};

export function ReportUploadPanel({
	onReportsChanged,
}: {
	onReportsChanged: () => void;
}) {
	const [rows, setRows] = useState<UploadResultRow[]>([]);
	const [isUploading, setIsUploading] = useState(false);
	const [sendErrorMessage, setSendErrorMessage] = useState<string | null>(null);
	const [isDraggedOver, setIsDraggedOver] = useState(false);

	// 重複は送った順に1件ずつ聞くので、まだ答えていない最初の1件が今の質問になる
	const awaitingIndex = rows.findIndex(
		(row) => row.outcome.kind === "awaitingReplace",
	);
	const isReplacing = rows.some((row) => row.outcome.kind === "replacing");
	// 置き換えが終わるまで次を聞かない。同じ報告書を指すファイルが2つあると、2つの置き換えが同時に走り、
	// あとに答えたほうではなく、サーバーであとに終わったほうが残ってしまうため
	const awaitingRow =
		awaitingIndex >= 0 && !isReplacing ? rows[awaitingIndex] : undefined;
	const isConfirming =
		isReplacing || rows.some((row) => row.outcome.kind === "awaitingReplace");
	// 確認の途中で新しく上げられると、前の送信の「置き換えますか？」と新しい送信の結果が混ざるので、確認が終わるまで受け付けない
	const isBusy = isUploading || isConfirming;

	async function uploadFiles(files: File[]) {
		if (files.length === 0 || isBusy) {
			return;
		}
		if (files.length > maxFilesPerUpload) {
			setRows([]);
			setSendErrorMessage(
				`1回に上げられるのは ${maxFilesPerUpload} 件までです（${files.length} 件選ばれています）。分けて上げてください`,
			);
			return;
		}

		setIsUploading(true);
		setSendErrorMessage(null);
		setRows([]);
		try {
			const uploadResponses = await uploadReports(files);
			// 結果は送った順に1件ずつ返るので、配列の位置で送ったファイルと組にする。
			// ファイル名で組にしないのは、別のフォルダから同じ名前のファイルを選んだとき、結果を取り違えるため
			if (uploadResponses.length !== files.length) {
				throw new Error("送ったファイルと結果の数が合いません");
			}
			setRows(
				uploadResponses.map((uploadResponse, index) =>
					toResultRow(files[index], uploadResponse),
				),
			);
			if (
				uploadResponses.some(
					(uploadResponse) => uploadResponse.status === "Registered",
				)
			) {
				onReportsChanged();
			}
		} catch (error) {
			setSendErrorMessage(toSendErrorMessage(error));
			// 送信の途中でサーバーが失敗したときは、それより前のファイルが登録されていることがあるので、一覧を読み直して見せる
			onReportsChanged();
		} finally {
			setIsUploading(false);
		}
	}

	async function answerReplace(index: number, shouldReplace: boolean) {
		const row = rows[index];
		if (row?.outcome.kind !== "awaitingReplace") {
			return;
		}
		if (!shouldReplace) {
			updateOutcome(index, { kind: "notReplaced" });
			return;
		}

		updateOutcome(index, { kind: "replacing" });
		try {
			await replaceReportFile(row.outcome.reportId, row.file);
			updateOutcome(index, { kind: "replaced" });
			onReportsChanged();
		} catch (error) {
			updateOutcome(index, {
				kind: "replaceFailed",
				status: error instanceof ApiResponseError ? error.status : null,
			});
		}
	}

	function updateOutcome(index: number, outcome: UploadOutcome) {
		setRows((currentRows) =>
			currentRows.map((row, rowIndex) =>
				rowIndex === index ? { ...row, outcome } : row,
			),
		);
	}

	// dragover と drop は使えない間も preventDefault する。しないと、ブラウザがファイルを開いて画面が切り替わってしまう
	function highlightDropZone(event: DragEvent<HTMLLabelElement>) {
		event.preventDefault();
		if (!isBusy) {
			setIsDraggedOver(true);
		}
	}

	function clearDropZoneHighlight(event: DragEvent<HTMLLabelElement>) {
		// 欄の中の文字の上に移ったときにも dragleave が起きるので、欄の外に出たときだけ戻す
		if (!event.currentTarget.contains(event.relatedTarget as Node | null)) {
			setIsDraggedOver(false);
		}
	}

	function uploadDroppedFiles(event: DragEvent<HTMLLabelElement>) {
		event.preventDefault();
		setIsDraggedOver(false);
		if (isBusy) {
			return;
		}

		// フォルダが入っていたら1件も送らない。Chrome はフォルダを含む送信そのものに失敗し（不確か）、
		// 一緒にドロップした正しいファイルも届かず、原因も分からないため。フォルダだけを外して送らないのは、
		// 利用者はフォルダの中のファイルも上がったと思いかねないため
		const containsFolder = Array.from(event.dataTransfer.items).some(
			(item) => item.webkitGetAsEntry()?.isDirectory === true,
		);
		if (containsFolder) {
			setRows([]);
			setSendErrorMessage(
				"フォルダは上げられません。フォルダを開き、中の Word ファイルを選んでドラッグしてください",
			);
			return;
		}

		void uploadFiles(Array.from(event.dataTransfer.files));
	}

	const zoneClassName = [
		"upload-zone",
		isDraggedOver ? "upload-zone--dragged-over" : "",
		isBusy ? "upload-zone--disabled" : "",
	]
		.filter((className) => className !== "")
		.join(" ");

	return (
		<section className="upload-panel" aria-label="報告書を上げる">
			<label
				className={zoneClassName}
				onDragOver={highlightDropZone}
				onDragLeave={clearDropZoneHighlight}
				onDrop={uploadDroppedFiles}
			>
				<input
					type="file"
					className="upload-zone__input"
					multiple
					accept=".docx"
					disabled={isBusy}
					onChange={(event) => {
						const files = Array.from(event.target.files ?? []);
						// 同じファイルを続けて選んでも change が起きるよう、選んだものを空に戻す
						event.target.value = "";
						void uploadFiles(files);
					}}
				/>
				{toZoneText(isUploading, isConfirming)}
			</label>

			{sendErrorMessage !== null && (
				<p className="upload-panel__error">{sendErrorMessage}</p>
			)}

			{rows.length > 0 && (
				<ul className="upload-results">
					{rows.map((row, index) => (
						// 同じ名前のファイルが並ぶことがあるので、key は送った順の位置にする
						// biome-ignore lint/suspicious/noArrayIndexKey: 行は送るたびに作り直し、並べ替えも途中の削除もしない
						<li key={index} className="upload-results__row">
							<span className="upload-results__file-name">{row.fileName}</span>
							<span>{toOutcomeText(row.outcome)}</span>
						</li>
					))}
				</ul>
			)}

			{awaitingRow !== undefined && (
				<ReplaceConfirmDialog
					key={awaitingIndex}
					fileName={awaitingRow.fileName}
					onAnswered={(shouldReplace) =>
						void answerReplace(awaitingIndex, shouldReplace)
					}
				/>
			)}
		</section>
	);
}

function toResultRow(
	file: File,
	uploadResponse: ReportUploadResponse,
): UploadResultRow {
	return {
		file,
		fileName: uploadResponse.fileName,
		outcome: toOutcome(uploadResponse),
	};
}

function toOutcome(uploadResponse: ReportUploadResponse): UploadOutcome {
	switch (uploadResponse.status) {
		case "Registered":
			return { kind: "registered" };
		case "Invalid":
			return { kind: "invalid", error: uploadResponse.error };
		case "Duplicate":
			// reportId が無いと置き換える先が分からないので、置き換えられなかったものとして出す
			return uploadResponse.reportId === null
				? { kind: "replaceFailed", status: null }
				: { kind: "awaitingReplace", reportId: uploadResponse.reportId };
	}
}

function toOutcomeText(outcome: UploadOutcome): string {
	switch (outcome.kind) {
		case "registered":
			return "登録しました";
		case "invalid":
			return outcome.error === null
				? "形式違い"
				: `形式違い: ${fileNameErrorMessages[outcome.error]}`;
		case "awaitingReplace":
			return "同じ報告書がすでにあります（確認待ち）";
		case "replacing":
			return "置き換えています…";
		case "replaced":
			return "置き換えました";
		case "notReplaced":
			return "置き換えませんでした";
		case "replaceFailed":
			return outcome.status === null
				? "置き換えられませんでした"
				: `置き換えられませんでした（${outcome.status}）`;
	}
}

function toZoneText(isUploading: boolean, isConfirming: boolean): string {
	if (isUploading) {
		return "上げています…";
	}
	if (isConfirming) {
		return "置き換えの確認が終わるまで、次のファイルは上げられません";
	}
	return "Word ファイル（.docx）をここにドラッグするか、クリックして選んでください。複数まとめて上げられます";
}

// 利用者に出す文は、状態コードを見てここで組み立てる（API の関数では作らない）
function toSendErrorMessage(error: unknown): string {
	if (!(error instanceof ApiResponseError)) {
		return `上げられませんでした。${checkReportsHint}`;
	}
	// 大きすぎて断られたときは、サーバーは1件も処理していないので、一覧を確かめるよう促さない
	if (error.status === payloadTooLargeStatus) {
		return `ファイルが大きすぎます（${error.status}）`;
	}
	return `上げられませんでした（${error.status}）。${checkReportsHint}`;
}
