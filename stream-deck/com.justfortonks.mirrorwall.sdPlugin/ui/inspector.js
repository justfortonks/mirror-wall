const select = document.querySelector("sdpi-select");
const notice = document.querySelector("#notice");
const datasource = select.getAttribute("datasource");
SDPIComponents.streamDeckClient.sendToPropertyInspector.subscribe(({ payload }) => {
  if (payload?.event !== datasource) return;
  notice.textContent = payload.notice;
  notice.hidden = !payload.notice;
  select.disabled = Boolean(payload.notice);
});
