import type { BillingInstruction, ReportResponse } from "../api/reports.ts";

const notePreviewLength = 20;

// 備考や金額など、値が無いときに出す印
const emptyValueLabel = "-";

const amountFormat = new Intl.NumberFormat("ja-JP");

const instructionLabels: Record<BillingInstruction, string> = {
	NoBilling: "請求なし",
	WithEstimate: "見積書あり",
	WithoutEstimate: "見積書なし",
};

export function ReportTable({ reports }: { reports: ReportResponse[] }) {
	return (
		<table className="report-table">
			<thead>
				<tr>
					<th>施設名</th>
					<th>作業日</th>
					<th>指示</th>
					<th>備考</th>
					<th className="report-table__amount">金額</th>
					<th>至急</th>
					<th>請求済み</th>
				</tr>
			</thead>
			<tbody>
				{reports.map((report) => (
					<tr key={report.id}>
						<td>{report.facilityName}</td>
						<td className="report-table__date">
							{formatWorkDate(report.workDate, report.sequenceNumber)}
						</td>
						<td
							className={
								report.billingInstruction === null
									? "report-table__unselected"
									: undefined
							}
						>
							{toInstructionLabel(report.billingInstruction)}
						</td>
						<td>{truncateNote(report.note)}</td>
						<td className="report-table__amount">
							{formatAmount(report.amount)}
						</td>
						<td>{report.isUrgent ? "至急" : ""}</td>
						<td>{report.isBilled ? "請求済み" : ""}</td>
					</tr>
				))}
			</tbody>
		</table>
	);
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

function formatAmount(amount: number | null): string {
	return amount === null ? emptyValueLabel : amountFormat.format(amount);
}

function toInstructionLabel(
	billingInstruction: BillingInstruction | null,
): string {
	return billingInstruction === null
		? "未選択"
		: instructionLabels[billingInstruction];
}
