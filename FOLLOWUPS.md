# Follow-ups

- **FIND-014** Apply a separate credential destination check to camera-advertised non-media SOAP services and event pull-point addresses. Both paths can create an authenticated client for a server other than the configured camera. [Service selection](OnvifServiceSelector.cs) · [Event subscription](ServicesImp/EventService1.cs)
- **FIND-015** Discard late recording-list and search results when their camera selection ends. Otherwise the Profile G tab can show the previous camera’s recordings and offer actions on their tokens using the newly selected camera. [Recording and search](samples/OnvifLib.Gui/ViewModels/RecordingViewModel.cs)
