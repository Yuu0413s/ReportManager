import { useLayoutEffect, useState } from "react";
import type {
	BillingInstruction,
	ReportResponse,
	ReportUpdateRequest,
	SaveOptions,
} from "../api/reports.ts";
import { AmountInput } from "./AmountInput.tsx";
import { DeleteConfirmDialog } from "./DeleteConfirmDialog.tsx";
import { NoteEditDialog } from "./NoteEditDialog.tsx";

const notePreviewLength = 20;

const emptyValueLabel = "-";

// <select> の値は文字列しか持てないので、「未選択」は空文字で表し、送るときは null に直す。
// 空文字のまま送ると、サーバーは定義に無い値として 400 にする
const unselectedValue = "";

const instructionLabels: Record<BillingInstruction, string> = {
	NoBilling: "請求なし",
	WithEstimate: "見積書あり",
	WithoutEstimate: "見積書なし",
};

const billingInstructions = Object.keys(
	instructionLabels,
) as BillingInstruction[];

export function ReportTable({
	reports,
	savingReportIds,
	openingReportIds,
	onReportChangesRequested,
	onInvalidAmountEntered,
	onReportFileOpenRequested,
	onReportDeleteRequested,
	onEditingChanged,
}: {
	reports: ReportResponse[];
	savingReportIds: ReadonlySet<number>;
	openingReportIds: ReadonlySet<number>;
	onReportChangesRequested: (
		report: ReportResponse,
		changes: ReportUpdateRequest,
		options: SaveOptions,
	) => Promise<boolean>;
	onInvalidAmountEntered: () => void;
	// reportLabel は失敗の文に出す名前。表と同じ書き方にするため、ここで作って渡す
	onReportFileOpenRequested: (
		report: ReportResponse,
		reportLabel: string,
	) => void;
	onReportDeleteRequested: (report: ReportResponse) => void;
	// 備考か金額を書いている間かどうか
	onEditingChanged: (isEditing: boolean) => void;
}) {
	const [editingNoteReportId, setEditingNoteReportId] = useState<number | null>(
		null,
	);
	const editingNoteReport = reports.find(
		(report) => report.id === editingNoteReportId,
	);
	const [deletingConfirmReportId, setDeletingConfirmReportId] = useState<
		number | null
	>(null);
	const deletingConfirmReport = reports.find(
		(report) => report.id === deletingConfirmReportId,
	);
	const [focusedAmountReportId, setFocusedAmountReportId] = useState<
		number | null
	>(null);
	// 真偽だけを持たないのは、別の行の金額欄へ移ったとき、前の欄の遅れた知らせで、今の欄まで離れたことにしないため。
	// ポップアップと同じく、その行が今の一覧にあるかも見る（消えた行の ID が残っても、自動の読み直しを止めない）
	const isEditing =
		editingNoteReport !== undefined ||
		reports.some((report) => report.id === focusedAmountReportId);

	// useEffect にしないのは、知らせが届くまでに間が空き、金額欄に入った直後に届いた一覧で欄が作り直されて、カーソルが外れるため
	useLayoutEffect(() => {
		onEditingChanged(isEditing);
		return () => onEditingChanged(false);
	}, [isEditing, onEditingChanged]);

	function requestOptimisticSave(
		report: ReportResponse,
		changes: ReportUpdateRequest,
	) {
		void onReportChangesRequested(report, changes, { isOptimistic: true });
	}

	return (
		<>
			<table className="report-table">
				<thead>
					<tr>
						<th>施設名</th>
						<th>作業日</th>
						<th>報告書</th>
						<th>指示</th>
						<th>備考</th>
						<th className="report-table__amount">金額</th>
						<th>至急</th>
						<th>請求済み</th>
						<th>削除</th>
					</tr>
				</thead>
				<tbody>
					{reports.map((report) => {
						const isSaving = savingReportIds.has(report.id);
						const reportLabel = toReportLabel(report);
						return (
							<tr
								key={report.id}
								className={
									report.isUrgent ? "report-table__row--urgent" : undefined
								}
							>
								<td>{report.facilityName}</td>
								<td className="report-table__date">
									{formatWorkDate(report.workDate, report.sequenceNumber)}
								</td>
								<td>
									<button
										type="button"
										className="report-table__button"
										aria-label={`${reportLabel} を開く`}
										disabled={isSaving || openingReportIds.has(report.id)}
										onClick={() =>
											onReportFileOpenRequested(report, reportLabel)
										}
									>
										開く
									</button>
								</td>
								<td>
									<select
										className={
											report.billingInstruction === null
												? "report-table__select report-table__unselected"
												: "report-table__select"
										}
										aria-label={`${reportLabel} の指示`}
										value={report.billingInstruction ?? unselectedValue}
										disabled={isSaving}
										onChange={(event) =>
											requestOptimisticSave(report, {
												billingInstruction: toBillingInstruction(
													event.target.value,
												),
											})
										}
									>
										<option value={unselectedValue}>未選択</option>
										{billingInstructions.map((billingInstruction) => (
											<option
												key={billingInstruction}
												value={billingInstruction}
											>
												{instructionLabels[billingInstruction]}
											</option>
										))}
									</select>
								</td>
								<td>
									{canHaveNote(report.billingInstruction) ? (
										<span className="report-table__note">
											<span>{truncateNote(report.note)}</span>
											<button
												type="button"
												className="report-table__button"
												aria-label={`${reportLabel} の備考を編集`}
												disabled={isSaving}
												onClick={() => setEditingNoteReportId(report.id)}
											>
												編集
											</button>
										</span>
									) : (
										emptyValueLabel
									)}
								</td>
								<td className="report-table__amount">
									{canHaveAmount(report.billingInstruction) ? (
										<AmountInput
											// 保存の成功・失敗で金額が変わったら作り直し、入力中の文字列を新しい金額に合わせる
											key={report.amount ?? "none"}
											amount={report.amount}
											isDisabled={isSaving}
											label={`${reportLabel} の金額`}
											onAmountCommitted={(amount) =>
												requestOptimisticSave(report, { amount })
											}
											onInvalidAmountEntered={onInvalidAmountEntered}
											onFocused={() => setFocusedAmountReportId(report.id)}
											onBlurred={() =>
												setFocusedAmountReportId((currentId) =>
													currentId === report.id ? null : currentId,
												)
											}
										/>
									) : (
										emptyValueLabel
									)}
								</td>
								<td>
									<input
										type="checkbox"
										className="report-table__checkbox"
										aria-label={`${reportLabel} を至急にする`}
										checked={report.isUrgent}
										disabled={isSaving}
										onChange={(event) =>
											requestOptimisticSave(report, {
												isUrgent: event.target.checked,
											})
										}
									/>
								</td>
								<td>
									<input
										type="checkbox"
										className="report-table__checkbox"
										aria-label={`${reportLabel} を請求済みにする`}
										checked={report.isBilled}
										disabled={isSaving}
										onChange={(event) =>
											requestOptimisticSave(report, {
												isBilled: event.target.checked,
											})
										}
									/>
								</td>
								<td>
									<button
										type="button"
										className="report-table__button"
										aria-label={`${reportLabel} を削除`}
										disabled={isSaving}
										onClick={() => setDeletingConfirmReportId(report.id)}
									>
										削除
									</button>
								</td>
							</tr>
						);
					})}
				</tbody>
			</table>
			{editingNoteReport !== undefined && (
				<NoteEditDialog
					key={editingNoteReport.id}
					reportLabel={toReportLabel(editingNoteReport)}
					initialNote={editingNoteReport.note}
					// 備考は先に書き換えない。保存が成功してポップアップが閉じるまで、一覧には前の備考を出す
					onSaveRequested={(note) =>
						onReportChangesRequested(
							editingNoteReport,
							{ note },
							{ isOptimistic: false },
						)
					}
					// 今開いている行のときだけ閉じる。前のポップアップの遅れた知らせで、あとから開いた行のポップアップを閉じないため
					onClosed={() =>
						setEditingNoteReportId((currentId) =>
							currentId === editingNoteReport.id ? null : currentId,
						)
					}
				/>
			)}
			{deletingConfirmReport !== undefined && (
				<DeleteConfirmDialog
					key={deletingConfirmReport.id}
					reportLabel={toReportLabel(deletingConfirmReport)}
					onAnswered={(shouldDelete) => {
						// 今開いている行のときだけ閉じる（備考のポップアップと同じ考え方）。
						// 送っている間ポップアップを開いたままにしないのは、結果が一覧（行が消える）とエラーの表示で分かるため
						setDeletingConfirmReportId((currentId) =>
							currentId === deletingConfirmReport.id ? null : currentId,
						);
						if (shouldDelete) {
							onReportDeleteRequested(deletingConfirmReport);
						}
					}}
				/>
			)}
		</>
	);
}

// サーバーの ReportService の canHaveNote と同じ決まり
function canHaveNote(billingInstruction: BillingInstruction | null): boolean {
	return (
		billingInstruction === "WithEstimate" ||
		billingInstruction === "WithoutEstimate"
	);
}

// サーバーの ReportService の canHaveAmount と同じ決まり
function canHaveAmount(billingInstruction: BillingInstruction | null): boolean {
	return billingInstruction === "WithoutEstimate";
}

function toBillingInstruction(value: string): BillingInstruction | null {
	return (
		billingInstructions.find(
			(billingInstruction) => billingInstruction === value,
		) ?? null
	);
}

function toReportLabel(report: ReportResponse): string {
	return `${report.facilityName} ${formatWorkDate(report.workDate, report.sequenceNumber)}`;
}

// Date に変換しないのは、new Date("2026-12-16") が UTC の0時として読まれ、
// ブラウザのタイムゾーンによっては前の日と表示されるため
function formatWorkDate(workDate: string, sequenceNumber: number): string {
	// replace は最初の "-" しか置き換えないので replaceAll を使う
	const date = workDate.replaceAll("-", "/");
	return sequenceNumber > 0 ? `${date}-${sequenceNumber}` : date;
}

// slice は UTF-16 の単位で数え、絵文字などの途中で切れて文字化けするので、Array.from で文字に分けて数える
function truncateNote(note: string | null): string {
	if (note === null || note === "") {
		return emptyValueLabel;
	}
	const characters = Array.from(note);
	if (characters.length <= notePreviewLength) {
		return note;
	}
	return `${characters.slice(0, notePreviewLength).join("")}…`;
}
