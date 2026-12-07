/* SPDX-License-Identifier: GPL-3.0-or-later
 * MMC/SCSITask setup follows NaiveTomcat/discprobe-macos (tools/mac/discprobe-spt.c).
 * This bridge only sends the commands used by the calibration reader.
 */
#include <CoreFoundation/CoreFoundation.h>
#include <IOKit/IOBSD.h>
#include <IOKit/IOCFPlugIn.h>
#include <IOKit/IOKitLib.h>
#include <IOKit/scsi-commands/SCSITaskLib.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

typedef struct {
    IOCFPlugInInterface **plugin;
    MMCDeviceInterface **mmc;
    SCSITaskDeviceInterface **device;
    int exclusive;
} optical_session;

void dis_optical_close(optical_session *session)
{
    if (session == NULL) return;
    if (session->device != NULL) {
        if (session->exclusive) (*session->device)->ReleaseExclusiveAccess(session->device);
        (*session->device)->Release(session->device);
    }
    if (session->mmc != NULL) (*session->mmc)->Release(session->mmc);
    if (session->plugin != NULL) IODestroyPlugInInterface(session->plugin);
    free(session);
}

static optical_session *open_service(io_service_t service)
{
    optical_session *session = calloc(1, sizeof(*session));
    if (session == NULL) return NULL;
    SInt32 score = 0;
    if (IOCreatePlugInInterfaceForService(service, kIOMMCDeviceUserClientTypeID,
            kIOCFPlugInInterfaceID, &session->plugin, &score) == KERN_SUCCESS &&
        session->plugin != NULL &&
        (*session->plugin)->QueryInterface(session->plugin, CFUUIDGetUUIDBytes(kIOMMCDeviceInterfaceID),
            (LPVOID *)&session->mmc) == S_OK && session->mmc != NULL) {
        session->device = (*session->mmc)->GetSCSITaskDeviceInterface(session->mmc);
    }
    if (session->device != NULL) return session;
    dis_optical_close(session);
    return NULL;
}

int dis_optical_open(const char *name, optical_session **output)
{
    *output = NULL;
    CFMutableDictionaryRef matching = IOBSDNameMatching(kIOMainPortDefault, 0, name);
    if (matching == NULL) return 1;
    io_registry_entry_t entry = IOServiceGetMatchingService(kIOMainPortDefault, matching);
    if (entry == IO_OBJECT_NULL) return 1;
    int optical = 0;
    while (entry != IO_OBJECT_NULL) {
        if (IOObjectConformsTo(entry, "IOCompactDiscServices") ||
            IOObjectConformsTo(entry, "IODVDServices") ||
            IOObjectConformsTo(entry, "IOBDServices")) optical = 1;
        if (optical) {
            optical_session *session = open_service(entry);
            if (session != NULL) {
                IOObjectRelease(entry);
                if ((*session->device)->ObtainExclusiveAccess(session->device) != kIOReturnSuccess) {
                    dis_optical_close(session);
                    return 2;
                }
                session->exclusive = 1;
                *output = session;
                return 0;
            }
        }
        io_registry_entry_t parent = IO_OBJECT_NULL;
        IOReturn result = IORegistryEntryGetParentEntry(entry, kIOServicePlane, &parent);
        IOObjectRelease(entry);
        entry = result == KERN_SUCCESS ? parent : IO_OBJECT_NULL;
    }
    return optical ? 3 : 1;
}

int dis_optical_execute(optical_session *session, uint8_t *cdb, uint8_t cdb_length,
    void *data, uint32_t length, uint8_t *sense_bytes)
{
    switch (cdb[0]) {
        case 0x12: case 0x1e: case 0x25: case 0x46: case 0xa8: case 0xbb: break;
        default: return -256;
    }
    SCSITaskInterface **task = (*session->device)->CreateSCSITask(session->device);
    if (task == NULL) return -257;
    IOReturn error = (*task)->SetCommandDescriptorBlock(task, cdb, cdb_length);
    if (error == kIOReturnSuccess && length > 0) {
        SCSITaskSGElement element = { .address = (IOVirtualAddress)data, .length = length };
        error = (*task)->SetScatterGatherEntries(task, &element, 1, length, kSCSIDataTransfer_FromTargetToInitiator);
    }
    if (error == kIOReturnSuccess) error = (*task)->SetTimeoutDuration(task, 10000);
    SCSITaskStatus status = 0;
    SCSI_Sense_Data sense = {0};
    UInt64 transferred = 0;
    if (error == kIOReturnSuccess)
        error = (*task)->ExecuteTaskSync(task, &sense, &status, &transferred);
    (*task)->Release(task);
    memcpy(sense_bytes, &sense, sizeof(sense) < 32 ? sizeof(sense) : 32);
    if (error != kIOReturnSuccess || transferred > length) return -258;
    return status != 0 ? -(int)status : (int)transferred;
}
